using System.Net;
using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Admin.UI.Pages;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Organisations.GetSecurityAlerts;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissions;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;
using EstateDataCollection.AzureFunctions.Admin.Routes.Admin;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Infrastructure.Persistence.Files;
using EstateDataCollection.Tests.Common.Builders;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.AdminUi;

public sealed class OperationalDashboardsPageRenderingTests
{
    private static RazorComponentRenderer CreateRenderer()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        return new RazorComponentRenderer(services, NullLoggerFactory.Instance);
    }

    private static AdminPageMeta CreateMeta(string title, string activeNav) =>
        new(Title: title, ActiveNav: activeNav, SignedInUser: "operator@education.gov.uk", AppVersion: "2026.12.22");

    [Fact]
    public void AppRoutes_AdminUi_Should_Format_Alerts_Bookmarks_And_OrgFiltered_Submission_Urls()
    {
        var submissionId = Guid.Parse("22222222-3333-4444-5555-666666666666");

        AppRoutes.AdminUi.Alerts.Should().Be("/manage/alerts");
        AppRoutes.AdminUi.WorkflowBookmarks.Should().Be("/manage/workflow/bookmarks");
        AppRoutes.AdminUi.AlertOrganisationDetail("so-acme estates").Should().Be("/manage/alerts/so-acme%20estates");
        AppRoutes.AdminUi.AlertOrganisationDetail("so-acme", "EICAR").Should().Be("/manage/alerts/so-acme?q=EICAR");
        AppRoutes.AdminUi.AlertsFiltered("so-acme", "trojan").Should().Be("/manage/alerts?orgKey=so-acme&q=trojan");
        AppRoutes.AdminUi.WorkflowBookmarksFiltered(
            pipelineName: "file-upload-preflight",
            status: "Suspended",
            overdueOnly: true,
            query: "trace-123")
            .Should().Be("/manage/workflow/bookmarks?pipelineName=file-upload-preflight&status=Suspended&overdueOnly=true&q=trace-123");
        AppRoutes.AdminUi.SubmissionDetailFiles(submissionId).Should().Be($"/manage/submissions/{submissionId}#submission-files");
        AppRoutes.AdminUi.SubmissionsFiltered(orgKey: "so-acme").Should().Be("/manage/submissions?orgKey=so-acme");
    }

    [Fact]
    public async Task AlertsPage_Should_Render_Kpis_Rollup_And_ReadOnly_DrillDown_Without_Quarantine_Downloads()
    {
        // Arrange
        var renderer = CreateRenderer();
        var now = new DateTimeOffset(2026, 12, 22, 10, 30, 0, TimeSpan.Zero);
        var submissionId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var eventId = Guid.NewGuid();

        var orgSummary = new OrganisationSecurityAlertSummary(
            OrgKey: "so-acme",
            DisplayName: "Acme Estates Surveyors",
            OrganisationStatus: OrganisationStatus.Suspended.ToNode(),
            ActorType: ActorType.Surveyor.ToNode(),
            TotalIncidents: 3,
            FirstIncidentAtUtc: now.AddDays(-2),
            LastIncidentAtUtc: now.AddMinutes(-20),
            LastEventId: eventId,
            LastSubmissionId: submissionId,
            LastFileId: fileId,
            RecentMalwareNames: ["EICAR-Test-File"]);

        var incident = new OrganisationSecurityFlag
        {
            EventId = eventId,
            OrgKey = "so-acme",
            SubmissionId = submissionId,
            FileId = fileId,
            SanitisedFileName = "malware-plan.pdf",
            Extension = ".pdf",
            Verdict = FileScanVerdict.Malicious,
            DefenderCorrelationId = "defender-corr-abc-123",
            MalwareNamesFound = ["EICAR-Test-File"],
            QuarantineBlobName = $"so-acme/{submissionId}/{fileId}",
            UploadedByActorId = "client-acme-01",
            OccurredAtUtc = now.AddMinutes(-20)
        };

        var result = new GetSecurityAlertsResult(
            Summaries: [orgSummary],
            TotalOrganisationsFlagged: 1,
            TotalIncidents: 3,
            OrganisationsActiveLast24Hours: 1,
            SuspendedOrRevokedOrganisations: 1,
            SelectedOrgKey: "so-acme",
            SelectedOrganisation: orgSummary,
            SelectedOrganisationFlags: [incident],
            AvailableOrgKeys: ["so-acme"],
            Query: null,
            IsStorageBacked: true,
            EvaluatedAtUtc: now);

        var vm = new AlertsViewModel(CreateMeta("Security Alerts - so-acme", "alerts"), result);

        // Act
        var html = await renderer.RenderComponentAsync<AlertsPage>(new Dictionary<string, object?> { ["Model"] = vm });
        var decoded = WebUtility.HtmlDecode(html);

        // Assert
        decoded.Should().NotContain("Platform default");
        decoded.Should().Contain("Security Alerts");
        decoded.Should().Contain("Quarantined binaries stay isolated in Landing Storage and are never accessed or downloaded from Admin.");
        decoded.Should().Contain("Acme Estates Surveyors");
        decoded.Should().Contain("so-acme");
        decoded.Should().Contain("Suspended");
        decoded.Should().Contain("EICAR-Test-File");
        decoded.Should().Contain("id=\"security-alerts-drilldown\"");
        decoded.Should().Contain("id=\"security-alerts-summary-table\"");
        decoded.Should().Contain("defender-corr-abc-123");
        decoded.Should().Contain($"data-copy-text=\"defender-corr-abc-123\"");
        decoded.Should().Contain($"so-acme/{submissionId}/{fileId}");
        decoded.Should().Contain($"/manage/submissions/{submissionId}#submission-files");
        decoded.Should().Contain("/manage/submissions?orgKey=so-acme");
        decoded.Should().Contain("href=\"/manage/alerts\" class=\"dfe-service-nav__link dfe-service-nav__link--active\"");
        decoded.Should().NotContain($"href=\"so-acme/{submissionId}/{fileId}\"");
        decoded.Should().NotContain("download=");
    }

    [Fact]
    public async Task AlertsPage_WhenNullStore_Should_Show_Storage_Disabled_Notice()
    {
        var renderer = CreateRenderer();
        var result = new GetSecurityAlertsResult(
            Summaries: [],
            TotalOrganisationsFlagged: 0,
            TotalIncidents: 0,
            OrganisationsActiveLast24Hours: 0,
            SuspendedOrRevokedOrganisations: 0,
            SelectedOrgKey: null,
            SelectedOrganisation: null,
            SelectedOrganisationFlags: [],
            AvailableOrgKeys: [],
            Query: null,
            IsStorageBacked: false,
            EvaluatedAtUtc: DateTimeOffset.UtcNow);

        var vm = new AlertsViewModel(CreateMeta("Security Alerts", "alerts"), result);

        var html = await renderer.RenderComponentAsync<AlertsPage>(new Dictionary<string, object?> { ["Model"] = vm });

        html.Should().Contain("id=\"alerts-storage-disabled-notice\"");
        html.Should().Contain("Files:Provider=Null");
    }

    [Fact]
    public async Task WorkflowBookmarksPage_Should_Render_Kpis_Overdue_Badge_SubmissionFiles_Link_And_Copyable_Traces()
    {
        // Arrange
        var renderer = CreateRenderer();
        var now = new DateTimeOffset(2026, 12, 22, 11, 0, 0, TimeSpan.Zero);
        var submissionId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        const string originTrace = "4bf92f3577b34da6a3ce929d0e0e4736";
        const string resumedTrace = "00f067aa0ba902b7a3ce929d0e0e9999";

        var bookmark = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.NewGuid(),
            OriginTraceId = originTrace,
            ResumedTraceId = resumedTrace,
            PipelineName = "file-upload-preflight",
            SuspendedAtStepId = "file-await-external-scan",
            WaitingForEvent = "FileScanVerdictReceived",
            CorrelationKey = fileId.ToString(),
            EntityType = "SubmissionFile",
            EntityRef = new Dictionary<string, string>
            {
                ["submissionId"] = submissionId.ToString(),
                ["fileId"] = fileId.ToString(),
                ["orgKey"] = "so-north",
                ["fileName"] = "roof-survey.jpg"
            },
            SuspendedAtUtc = now.AddMinutes(-75),
            ExpiresAtUtc = now.AddMinutes(-30),
            Status = WorkflowBookmarkStatus.Suspended,
            FailureSummary = "Awaiting Defender verdict past expected window",
            UpdatedAtUtc = now.AddMinutes(-75)
        };

        var diagItem = new WorkflowBookmarkDiagnosticItem(
            Bookmark: bookmark,
            Status: WorkflowBookmarkStatus.Suspended.ToNode(),
            IsOverdue: true,
            ElapsedDuration: TimeSpan.FromMinutes(75),
            SubmissionId: submissionId,
            FileId: fileId,
            OrgKey: "so-north",
            FileName: "roof-survey.jpg");

        var result = new GetWorkflowBookmarksResult(
            Bookmarks: [diagItem],
            TotalCount: 5,
            SuspendedCount: 2,
            OverdueCount: 1,
            TimedOutCount: 1,
            FailedCount: 1,
            CancelledCount: 0,
            ResumedCount: 1,
            AvailablePipelineNames: ["file-upload-preflight"],
            FilteredPipelineName: "file-upload-preflight",
            FilteredStatus: WorkflowBookmarkStatus.Suspended.ToNode(),
            OverdueOnly: true,
            Query: null,
            IsStorageBacked: true,
            EvaluatedAtUtc: now);

        var vm = new WorkflowBookmarksViewModel(CreateMeta("Workflow Bookmarks", "bookmarks"), result);

        // Act
        var html = await renderer.RenderComponentAsync<WorkflowBookmarksPage>(new Dictionary<string, object?> { ["Model"] = vm });
        var decoded = WebUtility.HtmlDecode(html);

        // Assert
        decoded.Should().NotContain("Platform default");
        decoded.Should().Contain("Workflow Bookmarks");
        decoded.Should().Contain("id=\"workflow-bookmarks-table\"");
        decoded.Should().Contain("file-upload-preflight");
        decoded.Should().Contain("file-await-external-scan");
        decoded.Should().Contain("Overdue");
        decoded.Should().Contain("1h 15m");
        decoded.Should().Contain("roof-survey.jpg");
        decoded.Should().Contain($"/manage/submissions/{submissionId}#submission-files");
        decoded.Should().Contain("/manage/submissions?orgKey=so-north");
        decoded.Should().Contain($"data-copy-text=\"{originTrace}\"");
        decoded.Should().Contain($"data-copy-text=\"{resumedTrace}\"");
        decoded.Should().Contain("Awaiting Defender verdict past expected window");
        decoded.Should().Contain("href=\"/manage/workflow/bookmarks\" class=\"dfe-service-nav__link dfe-service-nav__link--active\"");
    }

    [Fact]
    public void WorkflowBookmarkRowViewModel_FormatDuration_Should_Format_Seconds_Minutes_Hours_And_Days()
    {
        WorkflowBookmarkRowViewModel.FormatDuration(TimeSpan.Zero).Should().Be("< 1s");
        WorkflowBookmarkRowViewModel.FormatDuration(TimeSpan.FromSeconds(42)).Should().Be("42s");
        WorkflowBookmarkRowViewModel.FormatDuration(new TimeSpan(0, 14, 5)).Should().Be("14m 05s");
        WorkflowBookmarkRowViewModel.FormatDuration(new TimeSpan(2, 5, 0)).Should().Be("2h 05m");
        WorkflowBookmarkRowViewModel.FormatDuration(new TimeSpan(1, 3, 10, 0)).Should().Be("1d 3h 10m");
    }

    [Fact]
    public async Task SubmissionsPage_And_DetailPage_Should_Render_OwnerOrgKey_Filter_And_CrossLinks()
    {
        var renderer = CreateRenderer();
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var summary = new SubmissionSummaryBuilder()
            .WithSchema("cdc_survey", 1)
            .CreatedAt(now)
            .LastActivityAt(now)
            .Build() with { OwnerOrgKey = "so-west" };

        var listResult = new GetSubmissionsResult(
            Submissions: [summary],
            AvailableSchemaNames: ["cdc_survey"],
            SchemaName: null,
            SchemaVersion: null,
            Status: null,
            Query: null,
            OwnerOrgKey: "so-west",
            AvailableOrgKeys: ["so-east", "so-west"]);

        var listHtml = await renderer.RenderComponentAsync<SubmissionsPage>(new Dictionary<string, object?>
        {
            ["Model"] = new SubmissionsViewModel(CreateMeta("Submissions", "submissions"), listResult)
        });
        var decodedList = WebUtility.HtmlDecode(listHtml);

        decodedList.Should().Contain("id=\"orgKey\"");
        decodedList.Should().Contain("<option value=\"so-west\" selected");
        decodedList.Should().Contain("href=\"/manage/submissions?orgKey=so-west\"");

        var session = SubmissionSession.Create("cdc_survey", 1, ownerOrgKey: "so-west");
        var detail = new GetSubmissionDetailResultBuilder().WithSession(session).Build();
        var detailHtml = await renderer.RenderComponentAsync<SubmissionDetailPage>(new Dictionary<string, object?>
        {
            ["Model"] = new SubmissionDetailViewModel(CreateMeta("Submission", "submissions"), detail)
        });
        var decodedDetail = WebUtility.HtmlDecode(detailHtml);

        decodedDetail.Should().Contain("so-west");
        decodedDetail.Should().Contain("/manage/submissions?orgKey=so-west");
        decodedDetail.Should().Contain("/manage/alerts/so-west");
    }

    [Fact]
    public async Task GetAlertsPage_And_GetWorkflowBookmarksPage_Should_Parse_Filters_And_Render_Errors()
    {
        var renderer = CreateRenderer();
        var alertsUseCase = Substitute.For<IUseCase<GetSecurityAlertsResult, GetSecurityAlertsRequest>>();
        alertsUseCase.ExecuteAsync(Arg.Any<GetSecurityAlertsRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<GetSecurityAlertsResult>.Failure(Error.Failure("Storage.ReadFailed", "Core blob unavailable")));

        var alertsPage = new GetAlertsPage(alertsUseCase, renderer);
        var alertsContext = new DefaultHttpContext();
        alertsContext.Request.QueryString = new QueryString("?orgKey=so-acme&q=EICAR");

        var alertsResponse = await alertsPage.HandleAsync(alertsContext.Request, CancellationToken.None);
        var alertsContent = alertsResponse.Should().BeOfType<ContentResult>().Subject;
        alertsContent.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        alertsContent.Content.Should().Contain("govuk-error-summary");
        await alertsUseCase.Received(1).ExecuteAsync(
            Arg.Is<GetSecurityAlertsRequest>(r => r.OrgKey == "so-acme" && r.Query == "EICAR"),
            Arg.Any<CancellationToken>());

        var bookmarksUseCase = Substitute.For<IUseCase<GetWorkflowBookmarksResult, GetWorkflowBookmarksRequest>>();
        bookmarksUseCase.ExecuteAsync(Arg.Any<GetWorkflowBookmarksRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<GetWorkflowBookmarksResult>.Success(new GetWorkflowBookmarksResult(
                Bookmarks: [],
                TotalCount: 0,
                SuspendedCount: 0,
                OverdueCount: 0,
                TimedOutCount: 0,
                FailedCount: 0,
                CancelledCount: 0,
                ResumedCount: 0,
                AvailablePipelineNames: [],
                FilteredPipelineName: "file-upload-preflight",
                FilteredStatus: WorkflowBookmarkStatus.Suspended.ToNode(),
                OverdueOnly: true,
                Query: "abc",
                IsStorageBacked: true,
                EvaluatedAtUtc: DateTimeOffset.UtcNow)));

        var bookmarksPage = new GetWorkflowBookmarksPage(bookmarksUseCase, renderer);
        var bmContext = new DefaultHttpContext();
        bmContext.Request.QueryString = new QueryString("?pipelineName=file-upload-preflight&status=Suspended&overdueOnly=true&q=abc");

        var bmResponse = await bookmarksPage.HandleAsync(bmContext.Request, CancellationToken.None);
        var bmContent = bmResponse.Should().BeOfType<ContentResult>().Subject;
        bmContent.StatusCode.Should().Be(StatusCodes.Status200OK);
        await bookmarksUseCase.Received(1).ExecuteAsync(
            Arg.Is<GetWorkflowBookmarksRequest>(r =>
                r.PipelineName == "file-upload-preflight" &&
                r.Status == WorkflowBookmarkStatus.Suspended &&
                r.OverdueOnly &&
                r.Query == "abc"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void OperationalDashboardEndpoints_Should_Require_Operator_Role_And_AdminHost_Must_Have_Zero_LandingStorage_Dependencies()
    {
        var adminAssembly = typeof(GetAlertsPage).Assembly;
        var resolver = new FunctionAuthMetadataResolver(adminAssembly);

        foreach (var endpointName in new[]
        {
            GetAlertsPage.EndpointName,
            GetAlertOrganisationDetailPage.EndpointName,
            GetWorkflowBookmarksPage.EndpointName
        })
        {
            var metadata = resolver.ResolveByFunctionName(endpointName);
            metadata.AllowAnonymous.Should().BeFalse($"{endpointName} must never be anonymous.");
            metadata.RoleRequirements.Should().NotBeEmpty($"{endpointName} must require Operator role.");
            metadata.RoleRequirements
                .SelectMany(r => r)
                .Should().Contain(AdminRoleKeys.Operator);
        }

        // ADR 0023 / ADR 0033 host isolation: Admin assembly types must never depend on Landing Storage types.
        var forbiddenTypes = new[]
        {
            typeof(LandingBlobStorageOptions),
            typeof(ILandingBlobStore),
            typeof(ISasTokenGenerator)
        };

        var adminCtorParamTypes = adminAssembly.GetTypes()
            .SelectMany(t => t.GetConstructors())
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType)
            .ToArray();

        foreach (var forbidden in forbiddenTypes)
        {
            adminCtorParamTypes.Should().NotContain(forbidden,
                $"Admin host must remain strictly isolated from Landing Storage type {forbidden.Name}.");
        }
    }
}
