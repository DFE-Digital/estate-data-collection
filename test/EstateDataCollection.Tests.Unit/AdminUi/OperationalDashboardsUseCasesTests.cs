using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Files;
using EstateDataCollection.Application.UseCases.Organisations.GetSecurityAlerts;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissions;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;
using EstateDataCollection.Application.Workflow.Bookmarks;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.AdminUi;

public sealed class OperationalDashboardsUseCasesTests
{
    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    [Fact]
    public async Task GetSecurityAlerts_Should_Join_OrganisationEnvelopes_Compute_Kpis_And_Order_By_Latest_Incident()
    {
        // Arrange
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var flagStore = Substitute.For<IOrganisationSecurityFlagStore>();
        var envelopeStore = Substitute.For<IOrganisationEnvelopeStore>();

        var olderSubId = Guid.NewGuid();
        var newerSubId = Guid.NewGuid();
        var olderSummary = new OrganisationSecurityFlagSummary
        {
            OrgKey = "so-alpha",
            TotalIncidents = 2,
            FirstIncidentAtUtc = now.AddDays(-5),
            LastIncidentAtUtc = now.AddHours(-30),
            LastEventId = Guid.NewGuid(),
            LastSubmissionId = olderSubId,
            LastFileId = Guid.NewGuid(),
            RecentMalwareNames = ["Trojan:Win32/TestA"]
        };
        var newerSummary = new OrganisationSecurityFlagSummary
        {
            OrgKey = "so-beta",
            TotalIncidents = 4,
            FirstIncidentAtUtc = now.AddDays(-2),
            LastIncidentAtUtc = now.AddHours(-2),
            LastEventId = Guid.NewGuid(),
            LastSubmissionId = newerSubId,
            LastFileId = Guid.NewGuid(),
            RecentMalwareNames = ["EICAR-Test-File", "Malware.Generic"]
        };

        flagStore.ListSummariesAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<OrganisationSecurityFlagSummary>>.Success([olderSummary, newerSummary]));

        var alphaEnv = OrganisationEnvelope.Create("so-alpha", "Alpha Surveyors Ltd", now.AddDays(-10));
        var betaEnv = OrganisationEnvelope.Create("so-beta", "Beta Estates LLP", now.AddDays(-10))
            .Suspend("Repeated malware detections", now.AddHours(-1));

        envelopeStore.ListAsync(null, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<OrganisationEnvelope>>.Success([alphaEnv, betaEnv]));

        var sut = new GetSecurityAlertsUseCase(flagStore, envelopeStore, new FixedTimeProvider(now));

        // Act
        var result = (await sut.ExecuteAsync(new GetSecurityAlertsRequest())).ShouldSucceed();

        // Assert
        result.IsStorageBacked.Should().BeTrue();
        result.TotalOrganisationsFlagged.Should().Be(2);
        result.TotalIncidents.Should().Be(6);
        result.OrganisationsActiveLast24Hours.Should().Be(1);
        result.SuspendedOrRevokedOrganisations.Should().Be(1);
        result.AvailableOrgKeys.Should().Equal("so-alpha", "so-beta");
        result.SelectedOrgKey.Should().BeNull();
        result.SelectedOrganisation.Should().BeNull();
        result.SelectedOrganisationFlags.Should().BeEmpty();

        result.Summaries.Should().HaveCount(2);
        result.Summaries[0].OrgKey.Should().Be("so-beta");
        result.Summaries[0].DisplayName.Should().Be("Beta Estates LLP");
        result.Summaries[0].OrganisationStatus!.Key.Should().Be(OrganisationStatus.Suspended);
        result.Summaries[0].ActorType!.Key.Should().Be(ActorType.Surveyor);

        result.Summaries[1].OrgKey.Should().Be("so-alpha");
        result.Summaries[1].DisplayName.Should().Be("Alpha Surveyors Ltd");
        result.Summaries[1].OrganisationStatus!.Key.Should().Be(OrganisationStatus.Active);
    }

    [Fact]
    public async Task GetSecurityAlerts_WhenOrgKeySelected_Should_Load_Incident_DrillDown_And_Filter_By_Query()
    {
        // Arrange
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var flagStore = Substitute.For<IOrganisationSecurityFlagStore>();
        var envelopeStore = Substitute.For<IOrganisationEnvelopeStore>();

        var subId = Guid.NewGuid();
        var matchingFileId = Guid.NewGuid();
        var summary = new OrganisationSecurityFlagSummary
        {
            OrgKey = "so-beta",
            TotalIncidents = 2,
            FirstIncidentAtUtc = now.AddHours(-5),
            LastIncidentAtUtc = now.AddHours(-1),
            LastEventId = Guid.NewGuid(),
            LastSubmissionId = subId,
            LastFileId = matchingFileId,
            RecentMalwareNames = ["EICAR-Test-File", "Trojan:JS/Phish"]
        };

        flagStore.ListSummariesAsync(Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<OrganisationSecurityFlagSummary>>.Success([summary]));

        var flag1 = new OrganisationSecurityFlag
        {
            EventId = Guid.NewGuid(),
            OrgKey = "so-beta",
            SubmissionId = subId,
            FileId = matchingFileId,
            SanitisedFileName = "infected-plan.pdf",
            Extension = ".pdf",
            Verdict = FileScanVerdict.Malicious,
            DefenderCorrelationId = "def-corr-999",
            MalwareNamesFound = ["EICAR-Test-File"],
            QuarantineBlobName = $"so-beta/{subId}/{matchingFileId}",
            UploadedByActorId = "client-app-1",
            OccurredAtUtc = now.AddHours(-1)
        };
        var flag2 = new OrganisationSecurityFlag
        {
            EventId = Guid.NewGuid(),
            OrgKey = "so-beta",
            SubmissionId = Guid.NewGuid(),
            FileId = Guid.NewGuid(),
            SanitisedFileName = "other-photo.jpg",
            Extension = ".jpg",
            Verdict = FileScanVerdict.Malicious,
            DefenderCorrelationId = "def-corr-111",
            MalwareNamesFound = ["Trojan:JS/Phish"],
            OccurredAtUtc = now.AddHours(-5)
        };

        flagStore.ListFlagsAsync("so-beta", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<OrganisationSecurityFlag>>.Success([flag1, flag2]));

        envelopeStore.ListAsync(null, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<OrganisationEnvelope>>.Failure(Error.Failure("Storage.ReadFailed", "Unavailable")));

        var sut = new GetSecurityAlertsUseCase(flagStore, envelopeStore, new FixedTimeProvider(now));

        // Act
        var result = (await sut.ExecuteAsync(new GetSecurityAlertsRequest("SO-Beta", "def-corr-999"))).ShouldSucceed();

        // Assert — gracefully degrades without envelope store and filters drill-down incidents
        result.SelectedOrgKey.Should().Be("so-beta");
        result.SelectedOrganisation.Should().NotBeNull();
        result.SelectedOrganisation!.DisplayName.Should().BeNull();
        result.SelectedOrganisation.OrganisationStatus.Should().BeNull();
        result.SelectedOrganisationFlags.Should().ContainSingle();
        result.SelectedOrganisationFlags[0].FileId.Should().Be(matchingFileId);
        result.SelectedOrganisationFlags[0].QuarantineBlobName.Should().Be($"so-beta/{subId}/{matchingFileId}");
    }

    [Fact]
    public async Task GetSecurityAlerts_WhenBackedByNullStore_Should_Flag_IsStorageBacked_False()
    {
        // Arrange
        var sut = new GetSecurityAlertsUseCase(
            NullOrganisationSecurityFlagStore.Instance,
            Substitute.For<IOrganisationEnvelopeStore>());

        // Act
        var result = (await sut.ExecuteAsync(new GetSecurityAlertsRequest())).ShouldSucceed();

        // Assert
        result.IsStorageBacked.Should().BeFalse();
        result.Summaries.Should().BeEmpty();
        result.TotalIncidents.Should().Be(0);
    }

    [Fact]
    public async Task GetWorkflowBookmarks_Should_Compute_Kpis_Prioritise_Overdue_And_Extract_Entity_References()
    {
        // Arrange
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var bookmarkStore = Substitute.For<IWorkflowBookmarkStore>();
        var dispatcher = Substitute.For<IPipelineDispatcher>();

        dispatcher.GetRegisteredDefinitions().Returns([
            new WorkflowDefinition(
                Name: PipelineNames.FileUploadPreflight,
                Mode: WorkflowExecutionMode.Direct,
                Triggers: [],
                Steps: [],
                Domain: WorkflowPipelineDomain.FileIngestion)
        ]);

        var subOverdue = Guid.NewGuid();
        var fileOverdue = Guid.NewGuid();
        var overdueBookmark = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.NewGuid(),
            OriginTraceId = "0af7651916cd43dd8448eb211c80319c",
            PipelineName = PipelineNames.FileUploadPreflight,
            SuspendedAtStepId = "file-await-external-scan",
            WaitingForEvent = "FileScanVerdictReceived",
            CorrelationKey = fileOverdue.ToString(),
            EntityType = "SubmissionFile",
            EntityRef = new Dictionary<string, string>
            {
                ["submissionId"] = subOverdue.ToString(),
                ["fileId"] = fileOverdue.ToString(),
                ["orgKey"] = "so-alpha",
                ["fileName"] = "floorplan.pdf"
            },
            SuspendedAtUtc = now.AddMinutes(-55),
            ExpiresAtUtc = now.AddMinutes(-10),
            Status = WorkflowBookmarkStatus.Suspended,
            UpdatedAtUtc = now.AddMinutes(-55)
        };

        var activeBookmark = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.NewGuid(),
            OriginTraceId = "11112222333344445555666677778888",
            PipelineName = PipelineNames.FileUploadPreflight,
            SuspendedAtStepId = "file-await-external-scan",
            WaitingForEvent = "FileScanVerdictReceived",
            CorrelationKey = Guid.NewGuid().ToString(),
            SuspendedAtUtc = now.AddMinutes(-5),
            ExpiresAtUtc = now.AddMinutes(40),
            Status = WorkflowBookmarkStatus.Suspended,
            UpdatedAtUtc = now.AddMinutes(-5)
        };

        var failedBookmark = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.NewGuid(),
            OriginTraceId = "aaaa1111bbbb2222cccc3333dddd4444",
            ResumedTraceId = "eeee5555ffff66660000111122223333",
            PipelineName = PipelineNames.FileUploadPreflight,
            SuspendedAtStepId = "file-await-external-scan",
            WaitingForEvent = "FileScanVerdictReceived",
            CorrelationKey = Guid.NewGuid().ToString(),
            SuspendedAtUtc = now.AddMinutes(-20),
            CompletedAtUtc = now.AddMinutes(-18),
            Status = WorkflowBookmarkStatus.Failed,
            FailureSummary = "Spoofed MIME signature detected",
            UpdatedAtUtc = now.AddMinutes(-18)
        };

        var resumedBookmark = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.NewGuid(),
            PipelineName = PipelineNames.FileUploadPreflight,
            SuspendedAtStepId = "file-await-external-scan",
            WaitingForEvent = "FileScanVerdictReceived",
            CorrelationKey = Guid.NewGuid().ToString(),
            SuspendedAtUtc = now.AddMinutes(-15),
            CompletedAtUtc = now.AddMinutes(-14),
            Status = WorkflowBookmarkStatus.Resumed,
            ResumedPipelineName = PipelineNames.FileCleanTriage,
            UpdatedAtUtc = now.AddMinutes(-14)
        };

        bookmarkStore.ListAsync(null, null, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<WorkflowSuspensionBookmark>>.Success(
                [activeBookmark, failedBookmark, resumedBookmark, overdueBookmark]));

        var sut = new GetWorkflowBookmarksUseCase(bookmarkStore, dispatcher, new FixedTimeProvider(now));

        // Act — unfiltered view
        var allResult = (await sut.ExecuteAsync(new GetWorkflowBookmarksRequest())).ShouldSucceed();

        // Assert — KPIs + overdue sorted first + entity refs parsed
        allResult.IsStorageBacked.Should().BeTrue();
        allResult.TotalCount.Should().Be(4);
        allResult.SuspendedCount.Should().Be(2);
        allResult.OverdueCount.Should().Be(1);
        allResult.FailedCount.Should().Be(1);
        allResult.ResumedCount.Should().Be(1);
        allResult.TimedOutCount.Should().Be(0);
        allResult.CancelledCount.Should().Be(0);
        allResult.AvailablePipelineNames.Should().Contain(PipelineNames.FileUploadPreflight);

        allResult.Bookmarks.Should().HaveCount(4);
        allResult.Bookmarks[0].IsOverdue.Should().BeTrue();
        allResult.Bookmarks[0].SubmissionId.Should().Be(subOverdue);
        allResult.Bookmarks[0].FileId.Should().Be(fileOverdue);
        allResult.Bookmarks[0].OrgKey.Should().Be("so-alpha");
        allResult.Bookmarks[0].FileName.Should().Be("floorplan.pdf");
        allResult.Bookmarks[0].ElapsedDuration.Should().Be(TimeSpan.FromMinutes(55));

        // Act — overdue-only filter retains full KPI totals while narrowing items
        var overdueOnly = (await sut.ExecuteAsync(new GetWorkflowBookmarksRequest(OverdueOnly: true))).ShouldSucceed();
        overdueOnly.TotalCount.Should().Be(4);
        overdueOnly.OverdueCount.Should().Be(1);
        overdueOnly.Bookmarks.Should().ContainSingle();
        overdueOnly.Bookmarks[0].Bookmark.CorrelationKey.Should().Be(fileOverdue.ToString());

        // Act — query filter matches ResumedTraceId
        var byTrace = (await sut.ExecuteAsync(new GetWorkflowBookmarksRequest(Query: "eeee5555ffff"))).ShouldSucceed();
        byTrace.Bookmarks.Should().ContainSingle();
        byTrace.Bookmarks[0].Status.Key.Should().Be(WorkflowBookmarkStatus.Failed);
    }

    [Fact]
    public async Task GetWorkflowBookmarks_WhenBackedByNullStore_Should_Flag_IsStorageBacked_False()
    {
        // Arrange
        var sut = new GetWorkflowBookmarksUseCase(NullWorkflowBookmarkStore.Instance);

        // Act
        var result = (await sut.ExecuteAsync(new GetWorkflowBookmarksRequest())).ShouldSucceed();

        // Assert
        result.IsStorageBacked.Should().BeFalse();
        result.TotalCount.Should().Be(0);
        result.Bookmarks.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSubmissions_Should_Delegate_OwnerOrgKey_And_Collect_AvailableOrgKeys()
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var queryRepo = Substitute.For<ISubmissionQueryRepository>();
        var envelopeStore = Substitute.For<IOrganisationEnvelopeStore>();

        registry.ListSchemasAsync(null, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([new SchemaMetadataBuilder().WithName("cdc_survey").Build()]));

        var summary = new SubmissionSummaryBuilder()
            .WithSchema("cdc_survey", 1)
            .Build() with { OwnerOrgKey = "so-alpha" };

        queryRepo.ListSubmissionsAsync(null, null, null, null, Arg.Any<CancellationToken>(), "so-alpha")
            .Returns(Result<IReadOnlyList<SubmissionSummary>>.Success([summary]));

        envelopeStore.ListAsync(null, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<OrganisationEnvelope>>.Success([
                OrganisationEnvelope.Create("so-beta", "Beta Org", DateTimeOffset.UtcNow)
            ]));

        var sut = new GetSubmissionsUseCase(registry, queryRepo, envelopeStore);

        // Act
        var res = (await sut.ExecuteAsync(new GetSubmissionsRequest(OwnerOrgKey: "so-alpha"))).ShouldSucceed();

        // Assert
        res.OwnerOrgKey.Should().Be("so-alpha");
        res.AvailableOrgKeys.Should().Equal("so-alpha", "so-beta");
        res.Submissions.Should().ContainSingle();
    }
}
