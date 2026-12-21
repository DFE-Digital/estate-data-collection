using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Bookmarks;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Infrastructure.Persistence;
using EstateDataCollection.Infrastructure.Workflow.Bookmarks;
using EstateDataCollection.Infrastructure.Workflow.Pipelines;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Workflow;

public sealed class WorkflowBookmarkAndResumeTests
{
    [Fact]
    public async Task NullWorkflowBookmarkStore_Should_Return_NoOp_Success_And_Empty_Results()
    {
        var bookmark = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.CreateVersion7(),
            PipelineName = "test-pipeline",
            SuspendedAtStepId = "step-1",
            WaitingForEvent = "ExternalDone",
            CorrelationKey = "k1",
            SuspendedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        var saved = (await NullWorkflowBookmarkStore.Instance.SaveAsync(bookmark)).ShouldSucceed();
        saved.Bookmark.Should().Be(bookmark);
        saved.ETag.Should().BeNull();

        (await NullWorkflowBookmarkStore.Instance.GetAsync("test-pipeline", "k1")).ShouldSucceed().Should().BeNull();
        (await NullWorkflowBookmarkStore.Instance.ListAsync()).ShouldSucceed().Should().BeEmpty();
    }

    [Fact]
    public async Task BlobWorkflowBookmarkStore_Should_Persist_Metadata_And_Return_Conflict_On_ETag_Mismatch()
    {
        var blobServiceClient = Substitute.For<BlobServiceClient>();
        var containerClient = Substitute.For<BlobContainerClient>();
        var blobClient = Substitute.For<BlobClient>();

        blobServiceClient.GetBlobContainerClient("workflow-bookmarks").Returns(containerClient);
        containerClient.GetBlobClient("file-upload-preflight/sub-1_file-1.json").Returns(blobClient);

        BlobUploadOptions? capturedOptions = null;
        var uploadInfo = BlobsModelFactory.BlobContentInfo(
            new ETag("\"etag-v1\""),
            DateTimeOffset.UtcNow,
            Array.Empty<byte>(),
            string.Empty,
            string.Empty,
            string.Empty,
            0);
        var uploadResponse = Response.FromValue(uploadInfo, Substitute.For<Response>());

        blobClient
            .UploadAsync(Arg.Any<Stream>(), Arg.Do<BlobUploadOptions>(o => capturedOptions = o), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(uploadResponse));

        var store = new BlobWorkflowBookmarkStore(
            blobServiceClient,
            Options.Create(new BlobSubmissionRepositoryOptions()),
            new BlobWorkflowBookmarkStoreInstrumentation(NullLogger<BlobWorkflowBookmarkStore>.Instance));

        var bookmark = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.CreateVersion7(),
            OriginTraceId = "0af7651916cd43dd8448eb211c80319c",
            PipelineName = "file-upload-preflight",
            SuspendedAtStepId = "await-scan",
            WaitingForEvent = "FileScanVerdictReceived",
            CorrelationKey = "sub-1_file-1",
            SuspendedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(15),
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        var saved = (await store.SaveAsync(bookmark)).ShouldSucceed();
        saved.ETag.Should().Be("\"etag-v1\"");
        capturedOptions.Should().NotBeNull();
        capturedOptions!.Conditions.IfNoneMatch.Should().Be(ETag.All);
        capturedOptions.Metadata["bookmark_status"].Should().Be("Suspended");
        capturedOptions.Metadata["origin_trace_id"].Should().Be("0af7651916cd43dd8448eb211c80319c");
        capturedOptions.Metadata["pipeline_name"].Should().Be("file-upload-preflight");

        // Concurrency conflict (412) maps to ErrorCodes.WorkflowBookmarkConflict
        blobClient
            .UploadAsync(Arg.Any<Stream>(), Arg.Any<BlobUploadOptions>(), Arg.Any<CancellationToken>())
            .Returns<Task<Response<BlobContentInfo>>>(_ => throw new RequestFailedException(412, "PreconditionFailed"));

        var conflict = await store.SaveAsync(bookmark.MarkCancelled(DateTimeOffset.UtcNow), expectedETag: "\"stale\"");
        conflict.IsFailure.Should().BeTrue();
        conflict.Error.Code.Should().Be(ErrorCodes.WorkflowBookmarkConflict.GetName());
        conflict.Error.Type.Should().Be(ErrorType.Conflict);
    }

    [Fact]
    public async Task PipelineDispatcher_Should_Suspend_Persist_Bookmark_And_Resume_At_Target_Step_Retaining_Bookmark()
    {
        var executedSteps = new List<string>();
        string? observedOriginExecutionId = null;

        var step1 = new DelegateStep("step-1-prepare", (_, _, _) =>
        {
            executedSteps.Add("step-1-prepare");
            return Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(Succeeded: true)));
        });

        var step2 = new DelegateStep("step-2-suspend", (_, _, _) =>
        {
            executedSteps.Add("step-2-suspend");
            return Task.FromResult(Result<WorkflowStepOutcome>.Success(
                WorkflowStepOutcome.Suspend(
                    waitingForEvent: "BackgroundJobDone",
                    correlationKey: "corr-99",
                    resumeAtStepId: "step-3-finish",
                    entityType: "TestJob",
                    entityRef: new Dictionary<string, string> { ["jobId"] = "job-99" },
                    expiresAtUtc: DateTimeOffset.UtcNow.AddMinutes(30),
                    reason: "Waiting on background worker")));
        });

        var step3 = new DelegateStep("step-3-finish", (ctx, _, _) =>
        {
            executedSteps.Add("step-3-finish");
            observedOriginExecutionId = ExecutionScope.Current?.Context.GetValueOrDefault("execution.origin_id");
            ctx.GetRequiredItem<RehydratedJobItem>().JobId.Should().Be("job-99");
            return Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(Succeeded: true, Summary: "Finished")));
        });

        var definition = new WorkflowDefinition(
            Name: "async-job-pipeline",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [WorkflowTriggerBinding.ForEvent<StartJobEvent>()],
            Steps:
            [
                new WorkflowStepBinding("step-1-prepare"),
                new WorkflowStepBinding("step-2-suspend"),
                new WorkflowStepBinding("step-3-finish")
            ],
            OperationKind: WorkflowOperationKind.SubmissionFinalise,
            Domain: WorkflowPipelineDomain.General);

        var bookmarkStore = new InMemoryWorkflowBookmarkStore();
        var rehydrator = new TestJobRehydrator();
        var registry = TestValidationFactory.CreatePipelineRegistry([definition], includeBuiltIns: false);
        var runner = new WorkflowRunner([step1, step2, step3], registry, TestInstrumentation.ProcessExecution);
        var dispatcher = new PipelineDispatcher(
            registry,
            runner,
            NullPipelineQueue.Instance,
            Options.Create(new ContractGroupOptions()),
            TestInstrumentation.ProcessExecution,
            bookmarkStore: bookmarkStore,
            rehydrators: [rehydrator]);

        // Act 1: Initial run suspends at step 2 and persists bookmark with trace metadata
        using var initialActivity = new Activity("initial-request").Start();
        await using var suspendedRun = (await dispatcher.RunDirectContextForEventAsync(
            new StartJobEvent(),
            new PipelineContextRunInput())).ShouldSucceed();

        suspendedRun.Status.Should().Be(WorkflowRunStatus.Suspended);
        suspendedRun.PersistedBookmark.Should().NotBeNull();
        suspendedRun.PersistedBookmark!.Status.Should().Be(WorkflowBookmarkStatus.Suspended);
        suspendedRun.PersistedBookmark.OriginTraceId.Should().Be(initialActivity.TraceId.ToString());
        suspendedRun.PersistedBookmark.ResumeAtStepId.Should().Be("step-3-finish");
        executedSteps.Should().Equal("step-1-prepare", "step-2-suspend");

        var originExecutionId = suspendedRun.PersistedBookmark.OriginExecutionId;

        // Act 2: Resume skips steps 1 & 2, runs step 3, propagates origin_id, and retains Resumed bookmark
        executedSteps.Clear();
        using var resumeActivity = new Activity("resume-callback").Start();
        await using var resumedRun = (await dispatcher.ResumeAsync(
            "async-job-pipeline",
            "corr-99",
            new ResumeJobEvent())).ShouldSucceed();

        resumedRun.Status.Should().Be(WorkflowRunStatus.Completed);
        executedSteps.Should().Equal("step-3-finish");
        observedOriginExecutionId.Should().Be(originExecutionId.ToString());

        // Bookmark is retained in store with Resumed status + both trace IDs for support forensics
        var storedAfterResume = (await bookmarkStore.GetAsync("async-job-pipeline", "corr-99")).ShouldSucceed();
        storedAfterResume.Should().NotBeNull();
        storedAfterResume!.Bookmark.Status.Should().Be(WorkflowBookmarkStatus.Resumed);
        storedAfterResume.Bookmark.OriginExecutionId.Should().Be(originExecutionId);
        storedAfterResume.Bookmark.OriginTraceId.Should().Be(initialActivity.TraceId.ToString());
        storedAfterResume.Bookmark.ResumedTraceId.Should().Be(resumeActivity.TraceId.ToString());
        storedAfterResume.Bookmark.CompletedAtUtc.Should().NotBeNull();

        // Act 3: Duplicate resume attempt is rejected idempotently with Conflict
        var duplicateResume = await dispatcher.ResumeAsync("async-job-pipeline", "corr-99", new ResumeJobEvent());
        duplicateResume.IsFailure.Should().BeTrue();
        duplicateResume.Error.Code.Should().Be(ErrorCodes.WorkflowBookmarkConflict.GetName());
    }

    [Fact]
    public async Task PipelineDispatcher_ResumeAsync_Should_Mark_Expired_Bookmark_As_TimedOut()
    {
        var definition = new WorkflowDefinition(
            Name: "expiring-pipeline",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [],
            Steps: [new WorkflowStepBinding("step-1")],
            OperationKind: WorkflowOperationKind.SubmissionFinalise);

        var bookmarkStore = new InMemoryWorkflowBookmarkStore();
        await bookmarkStore.SaveAsync(new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.CreateVersion7(),
            PipelineName = "expiring-pipeline",
            SuspendedAtStepId = "step-0",
            ResumeAtStepId = "step-1",
            WaitingForEvent = "ExternalDone",
            CorrelationKey = "expired-key",
            EntityType = "TestJob",
            SuspendedAtUtc = DateTimeOffset.UtcNow.AddHours(-2),
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5),
            UpdatedAtUtc = DateTimeOffset.UtcNow.AddHours(-2)
        });

        var registry = TestValidationFactory.CreatePipelineRegistry([definition], includeBuiltIns: false);
        var runner = new WorkflowRunner([], registry, TestInstrumentation.ProcessExecution);
        var dispatcher = new PipelineDispatcher(
            registry,
            runner,
            NullPipelineQueue.Instance,
            Options.Create(new ContractGroupOptions()),
            TestInstrumentation.ProcessExecution,
            bookmarkStore: bookmarkStore,
            rehydrators: [new TestJobRehydrator()]);

        var result = await dispatcher.ResumeAsync("expiring-pipeline", "expired-key");
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(ErrorCodes.WorkflowBookmarkExpired.GetName());

        var stored = (await bookmarkStore.GetAsync("expiring-pipeline", "expired-key")).ShouldSucceed();
        stored!.Bookmark.Status.Should().Be(WorkflowBookmarkStatus.TimedOut);
        stored.Bookmark.FailureSummary.Should().NotBeNullOrWhiteSpace();
    }

    private sealed record StartJobEvent : IEvent;
    private sealed record ResumeJobEvent : IEvent;
    private sealed record RehydratedJobItem(string JobId) : IWorkflowContextItem;

    private sealed class TestJobRehydrator : IWorkflowContextRehydrator
    {
        public string EntityType => "TestJob";

        public Task<Result<PipelineContextRunInput>> RehydrateAsync(
            WorkflowSuspensionBookmark bookmark,
            IEvent? resumeEvent = null,
            CancellationToken cancellationToken = default)
        {
            var jobId = bookmark.EntityRef?.GetValueOrDefault("jobId") ?? "unknown";
            return Task.FromResult(Result<PipelineContextRunInput>.Success(
                new PipelineContextRunInput(ContextItems: [new RehydratedJobItem(jobId)])));
        }
    }

    private sealed class InMemoryWorkflowBookmarkStore : IWorkflowBookmarkStore
    {
        private readonly Dictionary<string, (WorkflowSuspensionBookmark Bookmark, string ETag)> _store = new(StringComparer.OrdinalIgnoreCase);
        private int _version;

        public Task<Result<WorkflowBookmarkRecord>> SaveAsync(
            WorkflowSuspensionBookmark bookmark,
            string? expectedETag = null,
            CancellationToken cancellationToken = default)
        {
            var key = $"{bookmark.PipelineName}::{bookmark.CorrelationKey}";
            if (string.IsNullOrWhiteSpace(expectedETag))
            {
                if (_store.ContainsKey(key))
                {
                    return Task.FromResult(Result<WorkflowBookmarkRecord>.Failure(
                        Error.Conflict(ErrorCodes.WorkflowBookmarkConflict, new { Message = "Already exists" })));
                }
            }
            else if (!_store.TryGetValue(key, out var existing) || existing.ETag != expectedETag)
            {
                return Task.FromResult(Result<WorkflowBookmarkRecord>.Failure(
                    Error.Conflict(ErrorCodes.WorkflowBookmarkConflict, new { Message = "ETag mismatch" })));
            }

            var newETag = $"\"v{++_version}\"";
            _store[key] = (bookmark, newETag);
            return Task.FromResult(Result<WorkflowBookmarkRecord>.Success(new WorkflowBookmarkRecord(bookmark, newETag)));
        }

        public Task<Result<WorkflowBookmarkRecord?>> GetAsync(
            string pipelineName,
            string correlationKey,
            CancellationToken cancellationToken = default)
        {
            var key = $"{pipelineName}::{correlationKey}";
            return Task.FromResult(Result<WorkflowBookmarkRecord?>.Success(
                _store.TryGetValue(key, out var entry)
                    ? new WorkflowBookmarkRecord(entry.Bookmark, entry.ETag)
                    : null));
        }

        public Task<Result<IReadOnlyList<WorkflowSuspensionBookmark>>> ListAsync(
            string? pipelineName = null,
            WorkflowBookmarkStatus? status = null,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<WorkflowSuspensionBookmark> results = _store.Values
                .Select(v => v.Bookmark)
                .Where(b => string.IsNullOrWhiteSpace(pipelineName) || string.Equals(b.PipelineName, pipelineName, StringComparison.OrdinalIgnoreCase))
                .Where(b => !status.HasValue || b.Status == status.Value)
                .ToArray();
            return Task.FromResult(Result<IReadOnlyList<WorkflowSuspensionBookmark>>.Success(results));
        }
    }

    private sealed class DelegateStep(
        string stepName,
        Func<WorkflowContext, WorkflowStepExecutionContext, CancellationToken, Task<Result<WorkflowStepOutcome>>> execute
    ) : WorkflowStepBase
    {
        public override string StepName => stepName;
        public override bool DefaultEnabled => true;
        public override SubmissionProcessDescriptor ProcessDescriptor => new(stepName, stepName);
        public override WorkflowEngineDescriptor EngineDescriptor => new(stepName, stepName, "test", "test step");

        public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
            WorkflowContext context,
            WorkflowStepExecutionContext stepContext,
            CancellationToken cancellationToken = default) =>
            execute(context, stepContext, cancellationToken);
    }
}
