using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissions;
using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Tests.Common.Builders;
using Xunit;

namespace EstateDataCollection.Tests.Unit.AdminUi;

public sealed class SubmissionViewModelPresentationTests
{
    private static AdminPageMeta CreateMeta(string activeNav) =>
        new("Title", activeNav, "admin@education.gov.uk", "2026.11.20");

    [Fact]
    public void StatisticsViewModel_Should_Project_Nav_State_Filter_Links_And_Recent_Submission_Tags()
    {
        // Arrange
        var id = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
        var summary = new SubmissionSummaryBuilder()
            .WithId(id)
            .WithSchema("cdc_survey", 2)
            .CreatedAt(now)
            .LastActivityAt(now)
            .WithIdentifier("URN", "104521")
            .WithDrafts(count: 2, lastDraftAtUtc: now)
            .WithLastAudit("CheckSubmission", SubmissionAuditOutcomeStatus.ReadyToFinalise, 200, now, totalEvents: 3)
            .Build();

        var statsResult = new GetSubmissionStatisticsResultBuilder()
            .WithSubmissionCounts(total: 1, draft: 1, draftWithPayload: 1, emptyDraft: 0, finalised: 0)
            .WithRecentActivity(last24Hours: 1, last7Days: 1)
            .WithArtefactTotals(totalDraftChunks: 2, totalAuditEvents: 3)
            .WithSchemaStatistic(
                "cdc_survey",
                version: 2,
                state: SchemaLifecycleState.Active,
                totalSubmissions: 1,
                draftSubmissions: 1,
                draftWithPayloadSubmissions: 1,
                totalDraftChunks: 2,
                totalAuditEvents: 3,
                lastActivityAtUtc: now)
            .WithRecentSubmission(summary)
            .WithAvailableSchemas("cdc_survey")
            .Build();

        // Act
        var statsVm = new StatisticsViewModel(CreateMeta("statistics"), statsResult);

        // Assert
        statsVm.Page.StatisticsNavLinkCssClass.Should().Contain("dfe-service-nav__link--active");
        statsVm.SchemaRows[0].DraftSubmissionsUrl.Should().Be("/manage/submissions?schemaName=cdc_survey&version=2&status=Draft");
        statsVm.RecentSubmissions[0].DetailUrl.Should().Be($"/manage/submissions/{id}");
        statsVm.RecentSubmissions[0].LifecycleTagCssClass.Should().Contain("govuk-tag--blue");
    }

    [Fact]
    public void SubmissionsViewModel_Should_Project_Active_Filters_Counts_And_Audit_Tags()
    {
        // Arrange
        var now = new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
        var summary = new SubmissionSummaryBuilder()
            .WithId(Guid.NewGuid())
            .WithSchema("cdc_survey", 2)
            .CreatedAt(now)
            .LastActivityAt(now)
            .WithIdentifier("URN", "104521")
            .WithDrafts(count: 2, lastDraftAtUtc: now)
            .WithLastAudit("CheckSubmission", SubmissionAuditOutcomeStatus.ReadyToFinalise, 200, now, totalEvents: 3)
            .Build();
        var result = new GetSubmissionsResult([summary], ["cdc_survey"], "cdc_survey", 2, SubmissionStatusFilter.Draft.ToNode(), null);

        // Act
        var listVm = new SubmissionsViewModel(CreateMeta("submissions"), result);

        // Assert
        listVm.HasActiveFilters.Should().BeTrue();
        listVm.DraftCount.Should().Be(1);
        listVm.Items[0].LastAuditTagCssClass.Should().Contain("govuk-tag--green");
    }

    [Fact]
    public void SubmissionDetailViewModel_Should_Format_Draft_Chunks_And_Audit_Processes()
    {
        // Arrange
        var session = SubmissionSession.Create("edc_payload", 1);
        session.AssignIdentifier("URN", "123456");
        var now = DateTimeOffset.UtcNow;

        var detail = new GetSubmissionDetailResultBuilder()
            .WithSession(session)
            .WithDraftItem($"{session.SubmissionId}/drafts/01.json", """{"urn":123456}""", now, sizeBytes: 14)
            .WithMergedDraftPayload("""{"urn":123456}""")
            .ReadyToFinalise(false)
            .WithPendingError("#/school_name", "Required", "REQ-1")
            .WithNextSteps("1 pending issue", "Resolve [REQ-1] #/school_name: Required")
            .WithIdentifier("URN", "123456")
            .WithAuditEntry(entry => entry
                .WithTimestamp(now)
                .WithAction("CheckSubmission")
                .WithActor("Acme Surveys (sub-acme-01)")
                .WithOutcome(SubmissionAuditOutcomeStatus.DraftPendingErrors, 200)
                .WithProcess(
                    SubmissionProcessCatalog.DraftPayloadMerger,
                    p => p.WithDurationMs(2).WithItemCount(1).WithSummary("Merged 1 chunk"))
                .WithProcess(
                    SubmissionProcessCatalog.QualityRulesValidator,
                    p => p.WithOutcome(SubmissionProcessOutcome.ValidationErrorsFound)
                        .WithDurationMs(4)
                        .WithItemCount(1)
                        .WithSummary("Evaluated 1 quality rule(s); 1 violation(s)")
                        .WithErrorCode("Validation.QualityRuleFailed")
                        .WithError("$.school_capacity", "Capacity must be positive", "RULE-CAP")))
            .Build();

        // Act
        var vm = new SubmissionDetailViewModel(CreateMeta("submissions"), detail);

        // Assert
        vm.IdentifierDisplay.Should().Be("URN: 123456");
        vm.FormattedMergedDraftPayload.Should().Contain("\"urn\": 123456");
        vm.DraftChunks[0].ShortBlobName.Should().Be("01.json");
        vm.AuditItems[0].HasActor.Should().BeTrue();
        vm.AuditItems[0].ActorDisplay.Should().Be("Acme Surveys (sub-acme-01)");
        vm.AuditItems[0].Processes[0].ProcessName.Should().Be("DraftPayloadMerger");
        vm.AuditItems[0].Processes[0].OutcomeTagCssClass.Should().Contain("govuk-tag--green");
        vm.AuditItems[0].Processes[0].HasErrorCode.Should().BeFalse();
        vm.AuditItems[0].Processes[0].HasErrors.Should().BeFalse();

        var ruleProcess = vm.AuditItems[0].Processes[1];
        ruleProcess.HasErrorCode.Should().BeTrue();
        ruleProcess.ErrorCode.Should().Be("Validation.QualityRuleFailed");
        ruleProcess.HasErrors.Should().BeTrue();
        ruleProcess.Errors.Should().ContainSingle();
        ruleProcess.Errors![0].HasPropertyPath.Should().BeTrue();
        ruleProcess.Errors[0].PropertyPath.Should().Be("$.school_capacity");
        ruleProcess.Errors[0].Message.Should().Be("[RULE-CAP] Capacity must be positive");
    }

    [Fact]
    public void SubmissionDetailViewModel_ProcessedBundlePrefix_Should_Omit_Legacy_Flat_Blob_And_Display_Bundle_Folder()
    {
        // Arrange
        var legacySession = SubmissionSession.Create("edc_payload", 1);
        legacySession.Finalise();
        var legacyBlobName = $"urn=104521/schema=edc_payload/v=1/{legacySession.SubmissionId}.json";
        var legacyDetail = new GetSubmissionDetailResultBuilder()
            .WithSession(legacySession)
            .WithProcessedArtefact(new SubmissionProcessedArtifact(
                BlobName: legacyBlobName,
                BlobUri: $"https://storage.local/processed/{legacyBlobName}",
                PayloadJson: """{"urn":104521}""",
                Sha256Hash: "ABC",
                SizeBytes: 14,
                FinalisedAtUtc: DateTimeOffset.UtcNow,
                Status: ProcessedArtifactStatus.ReadyForCde))
            .Build();

        var bundleSession = SubmissionSession.Create("edc_payload", 1);
        var expectedPrefix = $"urn=104521/schema=edc_payload/v=1/{bundleSession.SubmissionId}/";
        bundleSession.Finalise(expectedPrefix);
        var bundleBlobName = $"{expectedPrefix}payload.json";
        var bundleDetail = new GetSubmissionDetailResultBuilder()
            .WithSession(bundleSession)
            .WithProcessedArtefact(new SubmissionProcessedArtifact(
                BlobName: bundleBlobName,
                BlobUri: $"https://storage.local/processed/{bundleBlobName}",
                PayloadJson: """{"urn":104521}""",
                Sha256Hash: "ABC",
                SizeBytes: 14,
                FinalisedAtUtc: DateTimeOffset.UtcNow,
                Status: ProcessedArtifactStatus.ReadyForCde))
            .Build();

        // Act
        var legacyVm = new SubmissionDetailViewModel(CreateMeta("submissions"), legacyDetail);
        var bundleVm = new SubmissionDetailViewModel(CreateMeta("submissions"), bundleDetail);

        // Assert
        legacyVm.HasProcessedBundlePrefix.Should().BeFalse();
        legacyVm.ProcessedBundlePrefix.Should().BeEmpty();
        bundleVm.HasProcessedBundlePrefix.Should().BeTrue();
        bundleVm.ProcessedBundlePrefix.Should().Be(expectedPrefix);
    }
}
