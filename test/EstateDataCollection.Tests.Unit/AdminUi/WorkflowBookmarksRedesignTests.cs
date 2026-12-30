using System.Net;
using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarkDetail;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;
using EstateDataCollection.Application.Workflow.Bookmarks;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.AzureFunctions.Admin.Routes.Admin;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Tests.Common.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;
using msOptions = Microsoft.Extensions.Options.Options;

namespace EstateDataCollection.Tests.Unit.AdminUi;

public sealed class WorkflowBookmarksRedesignTests
{
    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static RazorComponentRenderer CreateRenderer()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        return new RazorComponentRenderer(services, NullLoggerFactory.Instance);
    }

    private static AdminPageMeta CreateMeta(string title) =>
        new(Title: title, ActiveNav: "bookmarks", SignedInUser: "operator@education.gov.uk", AppVersion: "2026.12.30");

    private static IPipelineDispatcher CreateFilePipelinesDispatcher()
    {
        var fileOptions = msOptions.Create(new FileManagementOptions());
        var preflight = new FileUploadPreflightPipeline();
        var clean = new FileCleanTriagePipeline();
        var malicious = new FileMaliciousTriagePipeline();
        var scanFailed = new FileScanFailedTriagePipeline();
        var draft = new SubmissionDraftPipeline();

        var definitions = new IBuiltInPipeline[] { preflight, clean, malicious, scanFailed, draft }
            .Select(p => new WorkflowDefinition(
                Name: p.Name,
                Mode: p.Mode,
                Triggers: p.Triggers,
                Steps: p.Steps,
                OperationKind: p.OperationKind,
                ErrorPolicy: p.ErrorPolicy,
                Domain: p.Domain,
                Continuations: p.Continuations))
            .ToArray();

        var stepPolicy = Substitute.For<IWorkflowStep>();
        stepPolicy.StepId.Returns(FilePolicyValidationWorkflowStep.Address);
        stepPolicy.DefaultEnabled.Returns(true);
        stepPolicy.EngineDescriptor.Returns(FilePolicyValidationWorkflowStep.Descriptor);

        var stepQuota = Substitute.For<IWorkflowStep>();
        stepQuota.StepId.Returns(FileQuotaCheckWorkflowStep.Address);
        stepQuota.DefaultEnabled.Returns(true);
        stepQuota.EngineDescriptor.Returns(FileQuotaCheckWorkflowStep.Descriptor);

        var stepAwait = new FileAwaitExternalScanWorkflowStep(fileOptions);

        var stepStream = Substitute.For<IWorkflowStep>();
        stepStream.StepId.Returns(FileStreamIntegrityWorkflowStep.Address);
        stepStream.DefaultEnabled.Returns(true);
        stepStream.EngineDescriptor.Returns(FileStreamIntegrityWorkflowStep.Descriptor);

        var stepContent = Substitute.For<IWorkflowStep>();
        stepContent.StepId.Returns(FileContentValidationWorkflowStep.Address);
        stepContent.DefaultEnabled.Returns(true);
        stepContent.EngineDescriptor.Returns(FileContentValidationWorkflowStep.Descriptor);

        var stepMeta = Substitute.For<IWorkflowStep>();
        stepMeta.StepId.Returns(FileMetadataInspectionWorkflowStep.Address);
        stepMeta.DefaultEnabled.Returns(false);
        stepMeta.EngineDescriptor.Returns(FileMetadataInspectionWorkflowStep.Descriptor);

        var stepQuarantine = Substitute.For<IWorkflowStep>();
        stepQuarantine.StepId.Returns(FileMaliciousQuarantineWorkflowStep.Address);
        stepQuarantine.DefaultEnabled.Returns(true);
        stepQuarantine.EngineDescriptor.Returns(FileMaliciousQuarantineWorkflowStep.Descriptor);

        var stepCleanup = Substitute.For<IWorkflowStep>();
        stepCleanup.StepId.Returns(FileLandingCleanupWorkflowStep.Address);
        stepCleanup.DefaultEnabled.Returns(true);
        stepCleanup.EngineDescriptor.Returns(FileLandingCleanupWorkflowStep.Descriptor);

        var stepFlag = Substitute.For<IWorkflowStep>();
        stepFlag.StepId.Returns(OrgSecurityFlagRecordingWorkflowStep.Address);
        stepFlag.DefaultEnabled.Returns(true);
        stepFlag.EngineDescriptor.Returns(OrgSecurityFlagRecordingWorkflowStep.Descriptor);

        var dispatcher = Substitute.For<IPipelineDispatcher>();
        dispatcher.GetRegisteredDefinitions().Returns(definitions);
        dispatcher.GetRegisteredSteps().Returns([
            stepPolicy,
            stepQuota,
            stepAwait,
            stepStream,
            stepContent,
            stepMeta,
            stepQuarantine,
            stepCleanup,
            stepFlag
        ]);
        return dispatcher;
    }

    [Fact]
    public void AppRoutes_WorkflowBookmarkDetail_Should_Format_And_Escape_Route_Segments()
    {
        AppRoutes.AdminUi.WorkflowBookmarkDetail("file-upload-preflight", "01a27fb3-0000-7000-8000-00000060a429")
            .Should().Be("/manage/workflow/bookmarks/file-upload-preflight/01a27fb3-0000-7000-8000-00000060a429");

        AppRoutes.AdminUi.WorkflowBookmarkDetail("file-upload-preflight", "key with space")
            .Should().Be("/manage/workflow/bookmarks/file-upload-preflight/key%20with%20space");
    }

    [Fact]
    public void WorkflowSuspensionBookmark_MarkFailed_Should_Retain_ResumedPipelineName_When_Provided()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var bookmark = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.NewGuid(),
            PipelineName = PipelineNames.FileUploadPreflight,
            SuspendedAtStepId = FileAwaitExternalScanWorkflowStep.Address,
            WaitingForEvent = FileAwaitExternalScanWorkflowStep.WaitingEventName,
            CorrelationKey = "file-1",
            SuspendedAtUtc = now.AddMinutes(-5),
            UpdatedAtUtc = now.AddMinutes(-5)
        };

        var withPipeline = bookmark.MarkFailed(Guid.NewGuid(), "trace-1", now, "Magic byte mismatch", PipelineNames.FileCleanTriage);
        withPipeline.Status.Should().Be(WorkflowBookmarkStatus.Failed);
        withPipeline.ResumedPipelineName.Should().Be(PipelineNames.FileCleanTriage);
        withPipeline.FailureSummary.Should().Be("Magic byte mismatch");

        var withoutPipeline = bookmark.MarkFailed(Guid.NewGuid(), "trace-2", now, "Rehydration failed");
        withoutPipeline.Status.Should().Be(WorkflowBookmarkStatus.Failed);
        withoutPipeline.ResumedPipelineName.Should().BeNull();
    }

    [Fact]
    public async Task GetWorkflowBookmarksUseCase_Should_Build_Ordered_PipelineSummaries_And_StepDisplayNames()
    {
        var now = new DateTimeOffset(2026, 12, 23, 14, 54, 0, TimeSpan.Zero);
        var store = Substitute.For<IWorkflowBookmarkStore>();
        var dispatcher = CreateFilePipelinesDispatcher();

        var overdue1 = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.NewGuid(),
            PipelineName = PipelineNames.FileUploadPreflight,
            SuspendedAtStepId = FileAwaitExternalScanWorkflowStep.Address,
            WaitingForEvent = FileAwaitExternalScanWorkflowStep.WaitingEventName,
            CorrelationKey = "01a27fb3-0000-7000-8000-00000060a429",
            EntityRef = new Dictionary<string, string> { ["fileName"] = "site-elevation.pdf" },
            SuspendedAtUtc = now.AddDays(-6).AddHours(-22),
            ExpiresAtUtc = now.AddDays(-6).AddHours(-21),
            Status = WorkflowBookmarkStatus.Suspended,
            UpdatedAtUtc = now.AddDays(-6).AddHours(-22)
        };

        var resumed = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.NewGuid(),
            PipelineName = PipelineNames.FileUploadPreflight,
            SuspendedAtStepId = FileAwaitExternalScanWorkflowStep.Address,
            WaitingForEvent = FileAwaitExternalScanWorkflowStep.WaitingEventName,
            CorrelationKey = "01a27fb3-0000-7000-8000-00000060a430",
            SuspendedAtUtc = now.AddHours(-2),
            CompletedAtUtc = now.AddHours(-1),
            Status = WorkflowBookmarkStatus.Resumed,
            ResumedPipelineName = PipelineNames.FileCleanTriage,
            UpdatedAtUtc = now.AddHours(-1)
        };

        store.ListAsync(null, null, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<WorkflowSuspensionBookmark>>.Success([overdue1, resumed]));

        var sut = new GetWorkflowBookmarksUseCase(store, dispatcher, new FixedTimeProvider(now));
        var result = (await sut.ExecuteAsync(new GetWorkflowBookmarksRequest(OverdueOnly: true))).ShouldSucceed();

        result.Bookmarks.Should().ContainSingle();
        result.Bookmarks[0].SuspendedAtStepDisplayName.Should().Be(FileAwaitExternalScanWorkflowStep.Descriptor.DisplayName);

        result.PipelineSummaries.Should().NotBeNull();
        result.PipelineSummaries!.Should().HaveCount(5);
        result.PipelineSummaries[0].PipelineName.Should().Be(PipelineNames.FileUploadPreflight);
        result.PipelineSummaries[0].WaitingCount.Should().Be(1);
        result.PipelineSummaries[0].OverdueCount.Should().Be(1);
        result.PipelineSummaries[0].ResumedCount.Should().Be(1);
        result.PipelineSummaries[1].OverdueCount.Should().Be(0);
    }

    [Fact]
    public async Task GetWorkflowBookmarkDetailUseCase_Should_Project_Steps_And_Continuations_Across_Lifecycle_Statuses()
    {
        var now = new DateTimeOffset(2026, 12, 23, 14, 54, 0, TimeSpan.Zero);
        var dispatcher = CreateFilePipelinesDispatcher();

        // 1. Suspended + Overdue
        var suspendedStore = Substitute.For<IWorkflowBookmarkStore>();
        var suspended = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.NewGuid(),
            PipelineName = PipelineNames.FileUploadPreflight,
            SuspendedAtStepId = FileAwaitExternalScanWorkflowStep.Address,
            WaitingForEvent = FileAwaitExternalScanWorkflowStep.WaitingEventName,
            CorrelationKey = "corr-overdue",
            SuspendedAtUtc = now.AddDays(-6),
            ExpiresAtUtc = now.AddDays(-5),
            Status = WorkflowBookmarkStatus.Suspended,
            UpdatedAtUtc = now.AddDays(-6)
        };
        suspendedStore.GetAsync(PipelineNames.FileUploadPreflight, "corr-overdue", Arg.Any<CancellationToken>())
            .Returns(Result<WorkflowBookmarkRecord?>.Success(new WorkflowBookmarkRecord(suspended, "\"e1\"")));

        var suspendedDetail = (await new GetWorkflowBookmarkDetailUseCase(suspendedStore, dispatcher, new FixedTimeProvider(now))
            .ExecuteAsync(new GetWorkflowBookmarkDetailRequest(PipelineNames.FileUploadPreflight, "corr-overdue"))).ShouldSucceed();

        suspendedDetail.Steps.Should().HaveCount(3);
        suspendedDetail.Steps[0].Status.Key.Should().Be(WorkflowBookmarkStepStatus.Completed);
        suspendedDetail.Steps[1].Status.Key.Should().Be(WorkflowBookmarkStepStatus.Completed);
        suspendedDetail.Steps[2].Status.Key.Should().Be(WorkflowBookmarkStepStatus.Paused);
        suspendedDetail.Steps[2].IsCurrentStep.Should().BeTrue();
        suspendedDetail.ContinuationBranches.Should().HaveCount(3);
        suspendedDetail.ContinuationBranches.Should().OnlyContain(b => b.Status.Key == WorkflowBookmarkStepStatus.CannotStartYet);
        suspendedDetail.ContinuationBranches[0].Steps.Should().Contain(s => s.StepId == FileMetadataInspectionWorkflowStep.Address && s.IsOptIn);

        // 2. Resumed into FileCleanTriage
        var resumedStore = Substitute.For<IWorkflowBookmarkStore>();
        var resumed = suspended.MarkResumed(Guid.NewGuid(), "trace-resumed", PipelineNames.FileCleanTriage, now, "Clean triage completed.");
        resumedStore.GetAsync(PipelineNames.FileUploadPreflight, "corr-overdue", Arg.Any<CancellationToken>())
            .Returns(Result<WorkflowBookmarkRecord?>.Success(new WorkflowBookmarkRecord(resumed, "\"e2\"")));

        var resumedDetail = (await new GetWorkflowBookmarkDetailUseCase(resumedStore, dispatcher, new FixedTimeProvider(now))
            .ExecuteAsync(new GetWorkflowBookmarkDetailRequest(PipelineNames.FileUploadPreflight, "corr-overdue"))).ShouldSucceed();

        resumedDetail.Steps.Should().OnlyContain(s => s.Status.Key == WorkflowBookmarkStepStatus.Completed);
        resumedDetail.ContinuationBranches[0].Status.Key.Should().Be(WorkflowBookmarkStepStatus.Completed);
        resumedDetail.ContinuationBranches[1].Status.Key.Should().Be(WorkflowBookmarkStepStatus.NotTaken);
        resumedDetail.ContinuationBranches[2].Status.Key.Should().Be(WorkflowBookmarkStepStatus.NotTaken);

        // 3. Failed inside FileCleanTriage continuation
        var failedBranchStore = Substitute.For<IWorkflowBookmarkStore>();
        var failedBranch = suspended.MarkFailed(Guid.NewGuid(), "trace-fail", now, "Spoofed MIME type", PipelineNames.FileCleanTriage);
        failedBranchStore.GetAsync(PipelineNames.FileUploadPreflight, "corr-overdue", Arg.Any<CancellationToken>())
            .Returns(Result<WorkflowBookmarkRecord?>.Success(new WorkflowBookmarkRecord(failedBranch, "\"e3\"")));

        var failedBranchDetail = (await new GetWorkflowBookmarkDetailUseCase(failedBranchStore, dispatcher, new FixedTimeProvider(now))
            .ExecuteAsync(new GetWorkflowBookmarkDetailRequest(PipelineNames.FileUploadPreflight, "corr-overdue"))).ShouldSucceed();

        failedBranchDetail.Steps.Should().OnlyContain(s => s.Status.Key == WorkflowBookmarkStepStatus.Completed);
        failedBranchDetail.ContinuationBranches[0].Status.Key.Should().Be(WorkflowBookmarkStepStatus.Failed);
        failedBranchDetail.ContinuationBranches[0].IsCurrentStep.Should().BeTrue();
        failedBranchDetail.ContinuationBranches[0].DetailNote.Should().Be("Spoofed MIME type");
        failedBranchDetail.ContinuationBranches[1].Status.Key.Should().Be(WorkflowBookmarkStepStatus.NotTaken);

        // 4. TimedOut
        var timedOutStore = Substitute.For<IWorkflowBookmarkStore>();
        var timedOut = suspended.MarkTimedOut(now, "trace-timeout");
        timedOutStore.GetAsync(PipelineNames.FileUploadPreflight, "corr-overdue", Arg.Any<CancellationToken>())
            .Returns(Result<WorkflowBookmarkRecord?>.Success(new WorkflowBookmarkRecord(timedOut, "\"e4\"")));

        var timedOutDetail = (await new GetWorkflowBookmarkDetailUseCase(timedOutStore, dispatcher, new FixedTimeProvider(now))
            .ExecuteAsync(new GetWorkflowBookmarkDetailRequest(PipelineNames.FileUploadPreflight, "corr-overdue"))).ShouldSucceed();

        timedOutDetail.Steps[2].Status.Key.Should().Be(WorkflowBookmarkStepStatus.TimedOut);
        timedOutDetail.ContinuationBranches.Should().OnlyContain(b => b.Status.Key == WorkflowBookmarkStepStatus.NotTaken);
    }

    [Fact]
    public async Task GetWorkflowBookmarkDetailUseCase_WhenNotFound_Should_Return_NotFound_Error()
    {
        var sut = new GetWorkflowBookmarkDetailUseCase(NullWorkflowBookmarkStore.Instance);
        var result = await sut.ExecuteAsync(new GetWorkflowBookmarkDetailRequest("file-upload-preflight", "missing-id"));

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public void WorkflowBookmarksViewModel_Should_Build_Gds_Summary_And_Unique_Accessible_Link_Suffixes()
    {
        var now = new DateTimeOffset(2026, 12, 23, 14, 54, 0, TimeSpan.Zero);

        static WorkflowBookmarkDiagnosticItem MakeOverdue(string key, DateTimeOffset ts)
        {
            var b = new WorkflowSuspensionBookmark
            {
                OriginExecutionId = Guid.NewGuid(),
                PipelineName = PipelineNames.FileUploadPreflight,
                SuspendedAtStepId = FileAwaitExternalScanWorkflowStep.Address,
                WaitingForEvent = FileAwaitExternalScanWorkflowStep.WaitingEventName,
                CorrelationKey = key,
                EntityRef = new Dictionary<string, string> { ["fileName"] = "site-elevation.pdf" },
                SuspendedAtUtc = ts.AddDays(-6),
                ExpiresAtUtc = ts.AddDays(-5),
                Status = WorkflowBookmarkStatus.Suspended,
                UpdatedAtUtc = ts.AddDays(-6)
            };

            return new WorkflowBookmarkDiagnosticItem(
                Bookmark: b,
                Status: WorkflowBookmarkStatus.Suspended.ToNode(),
                IsOverdue: true,
                ElapsedDuration: TimeSpan.FromDays(6),
                SubmissionId: Guid.NewGuid(),
                FileId: Guid.NewGuid(),
                OrgKey: "sub-local-surveyor-01",
                FileName: "site-elevation.pdf",
                SuspendedAtStepDisplayName: "Await External Defender Scan");
        }

        var item1 = MakeOverdue("01a27fb3-0000-7000-8000-00000060a429", now);
        var item2 = MakeOverdue("01a27fa8-0000-7000-8000-0000000c80a5", now);

        var result = new GetWorkflowBookmarksResult(
            Bookmarks: [item1, item2],
            TotalCount: 2,
            SuspendedCount: 2,
            OverdueCount: 2,
            TimedOutCount: 0,
            FailedCount: 0,
            CancelledCount: 0,
            ResumedCount: 0,
            AvailablePipelineNames: [PipelineNames.FileUploadPreflight],
            FilteredPipelineName: null,
            FilteredStatus: null,
            OverdueOnly: false,
            Query: null,
            IsStorageBacked: true,
            EvaluatedAtUtc: now);

        var vm = new WorkflowBookmarksViewModel(CreateMeta("Workflow bookmarks"), result);

        vm.StatusSummaryLead.Should().Be("2 bookmarks are overdue.");
        vm.StatusSummaryBody.Should().Be("Both are waiting for a file scan result.");
        vm.Items.Should().HaveCount(2);
        vm.Items[0].PrimaryLinkLabel.Should().Be("site-elevation.pdf");
        vm.Items[1].PrimaryLinkLabel.Should().Be("site-elevation.pdf");
        vm.Items[0].AccessibleLinkSuffix.Should().NotBe(vm.Items[1].AccessibleLinkSuffix);
        vm.Items[0].DetailUrl.Should().Be("/manage/workflow/bookmarks/file-upload-preflight/01a27fb3-0000-7000-8000-00000060a429");
    }

    [Fact]
    public async Task WorkflowBookmarkDetailPage_Should_Render_BackLink_BeforeMain_VerticalSteps_And_Copyable_Diagnostics_Without_InlineStyles()
    {
        var renderer = CreateRenderer();
        var now = new DateTimeOffset(2026, 12, 23, 14, 54, 0, TimeSpan.Zero);
        var submissionId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        const string originTrace = "4bf92f3577b34da6a3ce929d0e0e4736";
        const string resumedTrace = "00f067aa0ba902b7a3ce929d0e0e9999";

        var store = Substitute.For<IWorkflowBookmarkStore>();
        var bookmark = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.NewGuid(),
            OriginTraceId = originTrace,
            ResumedTraceId = resumedTrace,
            PipelineName = PipelineNames.FileUploadPreflight,
            SuspendedAtStepId = FileAwaitExternalScanWorkflowStep.Address,
            WaitingForEvent = FileAwaitExternalScanWorkflowStep.WaitingEventName,
            CorrelationKey = fileId.ToString(),
            EntityType = "SubmissionFile",
            EntityRef = new Dictionary<string, string>
            {
                ["submissionId"] = submissionId.ToString(),
                ["fileId"] = fileId.ToString(),
                ["orgKey"] = "sub-local-surveyor-01",
                ["fileName"] = "site-elevation.pdf"
            },
            SuspendedAtUtc = new DateTimeOffset(2026, 12, 16, 16, 33, 17, TimeSpan.Zero),
            ExpiresAtUtc = new DateTimeOffset(2026, 12, 16, 17, 18, 0, TimeSpan.Zero),
            Status = WorkflowBookmarkStatus.Suspended,
            Reason = "Upload initialised; awaiting direct upload to Landing Storage and Microsoft Defender malware scan.",
            UpdatedAtUtc = new DateTimeOffset(2026, 12, 16, 16, 33, 17, TimeSpan.Zero)
        };
        store.GetAsync(PipelineNames.FileUploadPreflight, fileId.ToString(), Arg.Any<CancellationToken>())
            .Returns(Result<WorkflowBookmarkRecord?>.Success(new WorkflowBookmarkRecord(bookmark, "\"etag\"")));

        var useCase = new GetWorkflowBookmarkDetailUseCase(store, CreateFilePipelinesDispatcher(), new FixedTimeProvider(now));
        var detailResult = (await useCase.ExecuteAsync(
            new GetWorkflowBookmarkDetailRequest(PipelineNames.FileUploadPreflight, fileId.ToString()))).ShouldSucceed();

        var vm = new WorkflowBookmarkDetailViewModel(CreateMeta("site-elevation.pdf - Workflow bookmarks"), detailResult);
        var html = await renderer.RenderComponentAsync<WorkflowBookmarkDetailPage>(new Dictionary<string, object?> { ["Model"] = vm });
        var decoded = WebUtility.HtmlDecode(html);

        // Native govuk-back-link placed before <main>
        var backLinkIndex = decoded.IndexOf("class=\"govuk-back-link\"", StringComparison.Ordinal);
        var mainIndex = decoded.IndexOf("<main ", StringComparison.Ordinal);
        backLinkIndex.Should().BeGreaterThan(0);
        mainIndex.Should().BeGreaterThan(backLinkIndex);

        // Strict CSP compliance — zero inline style attributes
        decoded.Should().NotContain("style=\"");

        // Header, short GDS status tag + plain-text detail, and cross-links
        decoded.Should().Contain("file-upload-preflight");
        decoded.Should().Contain("site-elevation.pdf");
        decoded.Should().Contain(">Overdue</strong>");
        decoded.Should().Contain("by 6 days — expired 16 Dec 2026, 17:18 UTC");
        decoded.Should().Contain("FileScanVerdictReceived");
        decoded.Should().Contain("/manage/submissions?orgKey=sub-local-surveyor-01");
        decoded.Should().Contain($"/manage/submissions/{submissionId}#submission-files");

        // Vertical step list with aria-current and continuation branches
        decoded.Should().Contain("aria-current=\"step\"");
        decoded.Should().Contain("Completed");
        decoded.Should().Contain("Paused here");
        decoded.Should().Contain("If clean: clean triage");
        decoded.Should().Contain("If malicious: malicious triage");
        decoded.Should().Contain("If the scan fails: scan failed triage");
        decoded.Should().Contain("(opt-in)");
        decoded.Should().Contain("Cannot start yet");

        // Diagnostics with copyable W3C trace IDs & raw step ID
        decoded.Should().Contain("id=\"workflow-bookmark-diagnostics\"");
        decoded.Should().Contain("file-await-external-scan");
        decoded.Should().Contain($"data-copy-text=\"{originTrace}\"");
        decoded.Should().Contain($"data-copy-text=\"{resumedTrace}\"");
    }

    [Fact]
    public async Task GetWorkflowBookmarkDetailPage_Should_Return_404_ErrorSummary_When_NotFound_And_Require_Operator_Role()
    {
        var renderer = CreateRenderer();
        var useCase = Substitute.For<IUseCase<GetWorkflowBookmarkDetailResult, GetWorkflowBookmarkDetailRequest>>();
        useCase.ExecuteAsync(Arg.Any<GetWorkflowBookmarkDetailRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<GetWorkflowBookmarkDetailResult>.Failure(
                Error.NotFound(ErrorCodes.WorkflowBookmarkNotFound, new { Message = "Bookmark not found." })));

        var endpoint = new GetWorkflowBookmarkDetailPage(useCase, renderer);
        var http = new DefaultHttpContext();

        var response = await endpoint.HandleAsync(http.Request, "file-upload-preflight", "missing-key", CancellationToken.None);
        var content = response.Should().BeOfType<ContentResult>().Subject;
        content.StatusCode.Should().Be(StatusCodes.Status404NotFound);
        content.Content.Should().Contain("govuk-error-summary");
        content.Content.Should().Contain("Back to workflow bookmarks");

        var resolver = new FunctionAuthMetadataResolver(typeof(GetWorkflowBookmarkDetailPage).Assembly);
        var metadata = resolver.ResolveByFunctionName(GetWorkflowBookmarkDetailPage.EndpointName);
        metadata.AllowAnonymous.Should().BeFalse();
        metadata.RoleRequirements.SelectMany(r => r).Should().Contain(AdminRoleKeys.Operator);
    }
}
