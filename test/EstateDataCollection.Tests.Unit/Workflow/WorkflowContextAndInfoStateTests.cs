using AwesomeAssertions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Workflow;

public sealed class WorkflowContextAndInfoStateTests
{
    private const string MinimalSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "properties": { "urn": { "type": "integer" } }
    }
    """;

    [Fact]
    public void WorkflowContext_Create_Should_Operate_Without_Schema_Or_Payload()
    {
        var customItem = new CustomWorkItem("doc-42");
        var context = WorkflowContext.Create(
            pipelineName: "file-clean-triage",
            operationKind: WorkflowOperationKind.SubmissionFinalise,
            items: [customItem]);

        context.TryGetSchema(out var schema).Should().BeFalse();
        schema.Should().BeNull();
        context.RawPayloadJson.Should().BeEmpty();
        context.Policy.Should().Be(EstateDataCollection.Domain.Schema.SchemaValidationPolicy.Default);
        context.GetRequiredItem<CustomWorkItem>().DocumentId.Should().Be("doc-42");

        var act = () => _ = context.Schema;
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void WorkflowContext_LegacyConstructor_Should_Seed_Schema_Payload_And_Ambient_ContextItems()
    {
        var resolved = new ResolvedSchemaBuilder()
            .WithSchemaJson(MinimalSchemaJson)
            .Build();
        var submissionId = Guid.CreateVersion7();

        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionDraft,
            resolved,
            """{"urn":100001}""",
            submissionId: submissionId);

        context.TryGetItem<SchemaContextItem>(out var schemaItem).Should().BeTrue();
        schemaItem!.Schema.Should().BeSameAs(resolved);
        context.TryGetItem<PayloadContextItem>(out var payloadItem).Should().BeTrue();
        payloadItem!.RawPayloadJson.Should().Be("""{"urn":100001}""");
        context.TryGetItem<SubmissionFlowContextItem>(out var flowItem).Should().BeTrue();
        flowItem!.SubmissionId.Should().Be(submissionId);
        context.TryGetItem<AmbientRuleContextItem>(out _).Should().BeTrue();
    }

    [Fact]
    public async Task WorkflowContext_DisposeAsync_Should_Dispose_Sync_And_Async_Items_Once()
    {
        var asyncItem = new AsyncDisposableItem();
        var syncItem = new SyncDisposableItem();

        var context = WorkflowContext.Create(
            pipelineName: "disposal-test",
            operationKind: WorkflowOperationKind.SubmissionFinalise,
            items: [asyncItem, syncItem]);

        await context.DisposeAsync();
        await context.DisposeAsync();

        asyncItem.DisposeCount.Should().Be(1);
        syncItem.DisposeCount.Should().Be(1);
    }

    [Fact]
    public async Task WorkflowRunner_ExecuteAsync_Should_Return_WorkflowCompletedInfo_With_Counts_And_Duration()
    {
        var stepA = new DelegateStep("step-a", (_, _, _) =>
            Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(Succeeded: true, Summary: "A ok"))));
        var stepB = new DelegateStep("step-b", (_, _, _) =>
            Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(Succeeded: true, Summary: "B ok"))));

        var definition = new WorkflowDefinition(
            Name: "test-completed",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [],
            Steps:
            [
                new WorkflowStepBinding("step-a"),
                new WorkflowStepBinding("step-b")
            ],
            OperationKind: WorkflowOperationKind.SubmissionFinalise,
            ErrorPolicy: WorkflowErrorPolicy.Hard,
            Domain: WorkflowPipelineDomain.General);

        var runner = new WorkflowRunner(
            [stepA, stepB],
            TestValidationFactory.CreatePipelineRegistry([definition], includeBuiltIns: false),
            TestInstrumentation.ProcessExecution);

        var context = WorkflowContext.Create(
            pipelineName: "test-completed",
            operationKind: WorkflowOperationKind.SubmissionFinalise);

        await using var execution = (await runner.ExecuteAsync(definition, context)).ShouldSucceed();

        execution.Status.Should().Be(WorkflowRunStatus.Completed);
        execution.IsCompleted.Should().BeTrue();
        execution.State.Should().BeOfType<WorkflowCompletedInfo>();

        var completed = (WorkflowCompletedInfo)execution.State;
        completed.StepsExecuted.Should().Be(2);
        completed.StepsSkipped.Should().Be(0);
        completed.HasBlockingIssues.Should().BeFalse();
        completed.CompletedAtUtc.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(5));
        completed.Duration.Should().BeGreaterThanOrEqualTo(TimeSpan.Zero);

        var report = execution.ToPayloadValidationReport();
        report.Errors.Should().BeEmpty();
        report.EngineTraces.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(ErrorCodes.StorageUploadFailed, true)]
    [InlineData(ErrorCodes.SchemaVerificationFailed, false)]
    public async Task WorkflowRunner_ExecuteAsync_Should_Return_WorkflowFailedInfo_With_Transient_Classification(
        ErrorCodes errorCode,
        bool expectedTransient)
    {
        var failingStep = new DelegateStep("failing-step", (_, _, _) =>
        {
            var err = errorCode == ErrorCodes.StorageUploadFailed
                ? Error.Failure(errorCode, new { Message = "transient storage error" })
                : Error.Validation(errorCode);
            return Task.FromResult(Result<WorkflowStepOutcome>.Failure(err));
        });

        var definition = new WorkflowDefinition(
            Name: "test-failed",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [],
            Steps: [new WorkflowStepBinding("failing-step")],
            OperationKind: WorkflowOperationKind.SubmissionFinalise);

        var runner = new WorkflowRunner(
            [failingStep],
            TestValidationFactory.CreatePipelineRegistry([definition], includeBuiltIns: false),
            TestInstrumentation.ProcessExecution);

        var context = WorkflowContext.Create("test-failed", WorkflowOperationKind.SubmissionFinalise);

        await using var execution = (await runner.ExecuteAsync(definition, context)).ShouldSucceed();

        execution.Status.Should().Be(WorkflowRunStatus.Failed);
        execution.IsFailed.Should().BeTrue();
        execution.State.Should().BeOfType<WorkflowFailedInfo>();

        var failed = (WorkflowFailedInfo)execution.State;
        failed.FailedStepId.Should().Be("failing-step");
        failed.RuntimeAddress.Should().Be("test-failed.failing-step");
        failed.IsTransient.Should().Be(expectedTransient);
        failed.Error.Should().NotBeNull();
    }

    [Fact]
    public async Task WorkflowRunner_ExecuteAsync_Should_Return_WorkflowSuspendedInfo_And_Halt_Remaining_Steps()
    {
        var step2Invoked = false;
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(15);

        var suspendStep = new DelegateStep("await-scan", (_, _, _) =>
            Task.FromResult(Result<WorkflowStepOutcome>.Success(
                WorkflowStepOutcome.Suspend(
                    waitingForEvent: "FileScanVerdictReceived",
                    correlationKey: "file-123",
                    resumeAtStepId: "post-scan",
                    entityType: "SubmissionFile",
                    entityRef: new Dictionary<string, string> { ["fileId"] = "file-123" },
                    expiresAtUtc: expiresAt,
                    reason: "Awaiting Defender malware verdict"))));

        var afterSuspendStep = new DelegateStep("post-scan", (_, _, _) =>
        {
            step2Invoked = true;
            return Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(Succeeded: true)));
        });

        var definition = new WorkflowDefinition(
            Name: "file-pipeline",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [],
            Steps:
            [
                new WorkflowStepBinding("await-scan"),
                new WorkflowStepBinding("post-scan")
            ],
            OperationKind: WorkflowOperationKind.SubmissionFinalise,
            Domain: WorkflowPipelineDomain.FileIngestion);

        var runner = new WorkflowRunner(
            [suspendStep, afterSuspendStep],
            TestValidationFactory.CreatePipelineRegistry([definition], includeBuiltIns: false),
            TestInstrumentation.ProcessExecution);

        var context = WorkflowContext.Create("file-pipeline", WorkflowOperationKind.SubmissionFinalise);

        await using var execution = (await runner.ExecuteAsync(definition, context)).ShouldSucceed();

        step2Invoked.Should().BeFalse();
        execution.Status.Should().Be(WorkflowRunStatus.Suspended);
        execution.IsSuspended.Should().BeTrue();
        execution.State.Should().BeOfType<WorkflowSuspendedInfo>();

        var suspended = (WorkflowSuspendedInfo)execution.State;
        suspended.WaitingForEvent.Should().Be("FileScanVerdictReceived");
        suspended.CorrelationKey.Should().Be("file-123");
        suspended.SuspendedStepId.Should().Be("await-scan");
        suspended.ResumeAtStepId.Should().Be("post-scan");
        suspended.RuntimeAddress.Should().Be("file-pipeline.await-scan");
        suspended.ExpiresAtUtc.Should().Be(expiresAt);

        execution.EngineTraces.Should().ContainSingle(t =>
            t.Outcome == SubmissionProcessOutcome.AwaitingExternal &&
            t.RuntimeAddress == "file-pipeline.await-scan");
        execution.ProcessesExecuted.Should().ContainSingle(p =>
            p.Outcome == SubmissionProcessOutcome.AwaitingExternal);
    }

    [Fact]
    public async Task WorkflowContext_When_PipelineName_Omitted_Should_Attach_NullPipelineContextItem_And_Fail_Registry_Lookup_While_Allowing_Explicit_Definition()
    {
        var resolved = new ResolvedSchemaBuilder()
            .WithSchemaJson(MinimalSchemaJson)
            .Build();

        // 1. Payload constructor without pipelineName attaches NullPipelineContextItem (no operationKind fallback)
        await using var unboundPayloadCtx = new WorkflowContext(
            WorkflowOperationKind.SubmissionDraft,
            resolved,
            """{"urn":100001}""");

        unboundPayloadCtx.PipelineName.Should().BeEmpty();
        unboundPayloadCtx.TryGetItem<NullPipelineContextItem>(out var nullItem).Should().BeTrue();
        nullItem.Should().BeSameAs(NullPipelineContextItem.Instance);

        // 2. WorkflowContext.Create without pipelineName behaves identically
        await using var unboundCreateCtx = WorkflowContext.Create(
            pipelineName: null,
            operationKind: WorkflowOperationKind.SubmissionFinalise);

        unboundCreateCtx.PipelineName.Should().BeEmpty();
        unboundCreateCtx.TryGetItem<NullPipelineContextItem>(out var createNullItem).Should().BeTrue();
        createNullItem.Should().BeSameAs(NullPipelineContextItem.Instance);

        // 3. Registry-based execution fails deterministically instead of guessing a pipeline
        var runner = TestValidationFactory.CreateWorkflowRunner();
        var lookupFailure = await runner.ExecuteAsync(unboundPayloadCtx);
        lookupFailure.IsFailure.Should().BeTrue();
        lookupFailure.Error.Description.Should().Be(WorkflowMessages.WorkflowPipelineNotSpecified);

        // 4. Explicit-definition execution continues cleanly and stamps definition.Name onto result
        var stepRan = false;
        var explicitStep = new DelegateStep("explicit-step", (_, _, _) =>
        {
            stepRan = true;
            return Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(Succeeded: true)));
        });
        var definition = new WorkflowDefinition(
            Name: "explicit-pipeline",
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [],
            Steps: [new WorkflowStepBinding("explicit-step")],
            OperationKind: WorkflowOperationKind.SubmissionFinalise);
        var explicitRunner = new WorkflowRunner(
            [explicitStep],
            TestValidationFactory.CreatePipelineRegistry([definition], includeBuiltIns: false),
            TestInstrumentation.ProcessExecution);

        await using var explicitExecution = (await explicitRunner.ExecuteAsync(definition, unboundCreateCtx)).ShouldSucceed();
        stepRan.Should().BeTrue();
        explicitExecution.IsCompleted.Should().BeTrue();
        explicitExecution.PipelineName.Should().Be("explicit-pipeline");
        explicitExecution.EngineTraces.Should().ContainSingle(t => t.RuntimeAddress == "explicit-pipeline.explicit-step");
    }

    [Fact]
    public void TestValidationFactory_CreateWorkflowRunner_Should_AutoDiscover_All_BuiltInPipelines_And_WorkflowSteps()
    {
        var applicationAssembly = typeof(IBuiltInPipeline).Assembly;
        var expectedPipelineCount = applicationAssembly.GetTypes()
            .Count(t => t is { IsClass: true, IsAbstract: false } && typeof(IBuiltInPipeline).IsAssignableFrom(t));
        var expectedStepTypes = applicationAssembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IWorkflowStep).IsAssignableFrom(t))
            .ToArray();

        var runner = TestValidationFactory.CreateWorkflowRunner();

        runner.GetRegisteredDefinitions().Should().HaveCount(expectedPipelineCount);
        runner.GetRegisteredSteps().Select(s => s.GetType()).Should().BeEquivalentTo(expectedStepTypes);
    }

    private sealed record CustomWorkItem(string DocumentId) : IWorkflowContextItem;

    private sealed class AsyncDisposableItem : IWorkflowContextItem, IAsyncDisposable
    {
        public int DisposeCount { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SyncDisposableItem : IWorkflowContextItem, IDisposable
    {
        public int DisposeCount { get; private set; }

        public void Dispose()
        {
            DisposeCount++;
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
