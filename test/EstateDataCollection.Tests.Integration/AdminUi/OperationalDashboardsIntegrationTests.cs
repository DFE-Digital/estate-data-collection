using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.AzureFunctions.Admin.Middleware;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.AzureFunctions.Admin.Routes.Admin;
using EstateDataCollection.AzureFunctions.Admin.Routes.Api;
using EstateDataCollection.AzureFunctions.Admin.Security;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web;
using EstateDataCollection.Common.Web.Middleware;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Common.Web.Security.Interfaces;
using EstateDataCollection.Domain;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Infrastructure;
using EstateDataCollection.Infrastructure.Persistence;
using EstateDataCollection.Infrastructure.Persistence.Files;
using EstateDataCollection.Infrastructure.Persistence.Organisations;
using EstateDataCollection.Infrastructure.Workflow.Bookmarks;
using EstateDataCollection.Tests.Common.Auth;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Integration.Builders;
using EstateDataCollection.Tests.Integration.Fixtures;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using msOptions = Microsoft.Extensions.Options.Options;

namespace EstateDataCollection.Tests.Integration.AdminUi;

[Collection("AzuriteCollection")]
public sealed class OperationalDashboardsIntegrationTests(AzuriteFixture fixture)
{
    [Fact]
    public async Task BlobOrganisationSecurityFlagStore_Should_ListSummaries_And_ListFlags_PerOrganisation()
    {
        // Arrange
        var containerName = $"orgs-{Guid.NewGuid():N}"[..24];
        var repoOptions = msOptions.Create(new BlobSubmissionRepositoryOptions
        {
            OrganisationsContainerName = containerName
        });

        var flagStore = new BlobOrganisationSecurityFlagStore(
            fixture.Client,
            repoOptions,
            new BlobOrganisationSecurityFlagStoreInstrumentation(NullLogger<BlobOrganisationSecurityFlagStore>.Instance));

        try
        {
            var now = DateTimeOffset.UtcNow;
            var sub1 = Guid.NewGuid();
            var sub2 = Guid.NewGuid();

            (await flagStore.AppendFlagAsync(new OrganisationSecurityFlag
            {
                EventId = Guid.NewGuid(),
                OrgKey = "so-alpha",
                SubmissionId = sub1,
                FileId = Guid.NewGuid(),
                SanitisedFileName = "first.pdf",
                Extension = ".pdf",
                Verdict = FileScanVerdict.Malicious,
                MalwareNamesFound = ["EICAR-1"],
                OccurredAtUtc = now.AddMinutes(-20)
            })).ShouldSucceed();

            (await flagStore.AppendFlagAsync(new OrganisationSecurityFlag
            {
                EventId = Guid.NewGuid(),
                OrgKey = "so-alpha",
                SubmissionId = sub1,
                FileId = Guid.NewGuid(),
                SanitisedFileName = "second.pdf",
                Extension = ".pdf",
                Verdict = FileScanVerdict.Malicious,
                DefenderCorrelationId = "corr-2",
                MalwareNamesFound = ["EICAR-2"],
                QuarantineBlobName = $"so-alpha/{sub1}/file2",
                OccurredAtUtc = now.AddMinutes(-5)
            })).ShouldSucceed();

            (await flagStore.AppendFlagAsync(new OrganisationSecurityFlag
            {
                EventId = Guid.NewGuid(),
                OrgKey = "so-beta",
                SubmissionId = sub2,
                FileId = Guid.NewGuid(),
                SanitisedFileName = "beta.jpg",
                Extension = ".jpg",
                Verdict = FileScanVerdict.Malicious,
                MalwareNamesFound = ["Trojan.Beta"],
                OccurredAtUtc = now.AddMinutes(-1)
            })).ShouldSucceed();

            // Act
            var summaries = (await flagStore.ListSummariesAsync()).ShouldSucceed();
            var alphaFlags = (await flagStore.ListFlagsAsync("so-alpha")).ShouldSucceed();

            // Assert
            summaries.Should().HaveCount(2);
            summaries[0].OrgKey.Should().Be("so-beta");
            summaries[0].TotalIncidents.Should().Be(1);
            summaries[1].OrgKey.Should().Be("so-alpha");
            summaries[1].TotalIncidents.Should().Be(2);
            summaries[1].RecentMalwareNames.Should().Contain(["EICAR-1", "EICAR-2"]);

            alphaFlags.Should().HaveCount(2);
            alphaFlags[0].SanitisedFileName.Should().Be("second.pdf");
            alphaFlags[0].DefenderCorrelationId.Should().Be("corr-2");
            alphaFlags[1].SanitisedFileName.Should().Be("first.pdf");
        }
        finally
        {
            await fixture.Client.GetBlobContainerClient(containerName).DeleteIfExistsAsync();
        }
    }

    [Fact]
    public async Task Alerts_And_WorkflowBookmarks_AdminPages_Should_Render_Live_Azurite_Data()
    {
        // Arrange
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var orgContainer = $"orgs{suffix}";
        var bookmarksContainer = $"bmk{suffix}";

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:BlobStorage"] = fixture.ConnectionString,
                ["Files:Provider"] = nameof(FileStorageProviderKind.AzureBlob),
                ["Blob:Submission:OrganisationsContainerName"] = orgContainer,
                ["Blob:Submission:WorkflowBookmarksContainerName"] = bookmarksContainer
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddFunctions(typeof(GetAlertsPage).Assembly);
        services.AddApplication();
        services.AddDomain();
        services.AddInfrastructure(config);
        services.AddScoped<RazorComponentRenderer>();

        try
        {
            await using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();

            var envStore = scope.ServiceProvider.GetRequiredService<IOrganisationEnvelopeStore>();
            var flagStore = scope.ServiceProvider.GetRequiredService<IOrganisationSecurityFlagStore>();
            var bookmarkStore = scope.ServiceProvider.GetRequiredService<IWorkflowBookmarkStore>();

            var now = DateTimeOffset.UtcNow;
            var subId = Guid.NewGuid();
            var fileId = Guid.NewGuid();

            (await envStore.SaveAsync(
                OrganisationEnvelope.Create("so-live", "Live Surveyor Co", now))).ShouldSucceed();

            (await flagStore.AppendFlagAsync(new OrganisationSecurityFlag
            {
                EventId = Guid.NewGuid(),
                OrgKey = "so-live",
                SubmissionId = subId,
                FileId = fileId,
                SanitisedFileName = "eicar.pdf",
                Extension = ".pdf",
                Verdict = FileScanVerdict.Malicious,
                DefenderCorrelationId = "def-live-001",
                MalwareNamesFound = ["EICAR-Test-File"],
                OccurredAtUtc = now.AddMinutes(-2)
            })).ShouldSucceed();

            (await bookmarkStore.SaveAsync(new WorkflowSuspensionBookmark
            {
                OriginExecutionId = Guid.NewGuid(),
                OriginTraceId = "abcdef0123456789abcdef0123456789",
                PipelineName = "file-upload-preflight",
                SuspendedAtStepId = "file-await-external-scan",
                WaitingForEvent = "FileScanVerdictReceived",
                CorrelationKey = fileId.ToString(),
                EntityType = "SubmissionFile",
                EntityRef = new Dictionary<string, string>
                {
                    ["submissionId"] = subId.ToString(),
                    ["fileId"] = fileId.ToString(),
                    ["orgKey"] = "so-live",
                    ["fileName"] = "eicar.pdf"
                },
                SuspendedAtUtc = now.AddMinutes(-60),
                ExpiresAtUtc = now.AddMinutes(-15),
                Status = WorkflowBookmarkStatus.Suspended,
                UpdatedAtUtc = now.AddMinutes(-60)
            })).ShouldSucceed();

            // Act
            var alertsRes = await scope.ServiceProvider.GetRequiredService<GetAlertOrganisationDetailPage>()
                .HandleAsync(HttpRequestBuilder.Empty(), "so-live", CancellationToken.None);
            var bookmarksRes = await scope.ServiceProvider.GetRequiredService<GetWorkflowBookmarksPage>()
                .HandleAsync(new HttpRequestBuilder().WithQuery("overdueOnly", "true").Build(), CancellationToken.None);
            var bookmarkDetailRes = await scope.ServiceProvider.GetRequiredService<GetWorkflowBookmarkDetailPage>()
                .HandleAsync(HttpRequestBuilder.Empty(), "file-upload-preflight", fileId.ToString(), CancellationToken.None);

            // Assert
            var alertsHtml = WebUtility.HtmlDecode(alertsRes.Should().BeOfType<ContentResult>().Subject.Content!);
            alertsHtml.Should().Contain("Live Surveyor Co");
            alertsHtml.Should().Contain("def-live-001");
            alertsHtml.Should().Contain("EICAR-Test-File");
            alertsHtml.Should().Contain($"/manage/submissions/{subId}#submission-files");

            var bookmarksHtml = WebUtility.HtmlDecode(bookmarksRes.Should().BeOfType<ContentResult>().Subject.Content!);
            bookmarksHtml.Should().Contain("file-upload-preflight");
            bookmarksHtml.Should().Contain("Overdue");
            bookmarksHtml.Should().Contain($"/manage/workflow/bookmarks/file-upload-preflight/{fileId}");

            var bookmarkDetailHtml = WebUtility.HtmlDecode(bookmarkDetailRes.Should().BeOfType<ContentResult>().Subject.Content!);
            bookmarkDetailHtml.Should().Contain("eicar.pdf");
            bookmarkDetailHtml.Should().Contain("Overdue");
            bookmarkDetailHtml.Should().Contain("abcdef0123456789abcdef0123456789");
            bookmarkDetailHtml.Should().Contain($"/manage/submissions/{subId}#submission-files");
        }
        finally
        {
            await fixture.Client.GetBlobContainerClient(orgContainer).DeleteIfExistsAsync();
            await fixture.Client.GetBlobContainerClient(bookmarksContainer).DeleteIfExistsAsync();
        }
    }
}

public sealed class OperationalDashboardsAuthIntegrationTests
{
    private const string AllowedTenantId = "9c7d9dd3-840c-4b3f-818e-552865082e16";

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Theory]
    [InlineData(GetAlertsPage.EndpointName, "/manage/alerts")]
    [InlineData(GetAlertOrganisationDetailPage.EndpointName, "/manage/alerts/so-acme")]
    [InlineData(GetWorkflowBookmarksPage.EndpointName, "/manage/workflow/bookmarks")]
    [InlineData(GetWorkflowBookmarkDetailPage.EndpointName, "/manage/workflow/bookmarks/file-upload-preflight/test-key")]
    public async Task OperationalDashboards_Should_Enforce_Operator_Role_In_AdminAuth_Pipeline(
        string endpointName,
        string path)
    {
        // Arrange
        using var idp = new TestOidcIdentityProvider();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AzureWebJobsStorage"] = "UseDevelopmentStorage=true",
                ["WEBSITE_AUTH_ENABLED"] = "True",
                ["Security:AdminAuth:Mode"] = nameof(AdminAuthMode.EasyAuth),
                ["Security:AdminAuth:AllowedTenantIds:0"] = AllowedTenantId,
                ["Security:AdminAuth:AutomationJwt:Issuer"] = idp.Issuer,
                ["Security:AdminAuth:AutomationJwt:Audience"] = "api://edc-admin",
                ["Security:AdminAuth:AutomationJwt:OidcDiscoveryUrl"] = idp.DiscoveryUrl
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment());
        services.AddFunctions(typeof(GetAdminSchemasEndpoint).Assembly);
        services.Replace(ServiceDescriptor.Singleton<IOidcConfigurationManagerProvider>(
            new OidcConfigurationManagerProvider(idp.MessageHandler)));
        services.TryAddSingleton<IJwtAuthPolicy, AdminJwtAuthPolicy>();
        services.AddScoped<RazorComponentRenderer>();
        services.AddApplication();
        services.AddDomain();
        services.AddInfrastructure(config);

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        // Act 1 — Non-operator blocked with 403
        var deniedCtx = CreateEasyAuthContext(path, "viewer@education.gov.uk", ["Some.Other.Role"]);
        var deniedExecuted = await InvokeAdminAuthAsync(provider, deniedCtx, endpointName);
        deniedExecuted.Should().BeFalse();
        deniedCtx.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // Act 2 — Operator allowed (Entra App Role mapped to AdminRoleKeys.Operator)
        var allowedCtx = CreateEasyAuthContext(path, "operator@education.gov.uk", ["Edc.Admin.Operator"]);
        var allowedExecuted = await InvokeAdminAuthAsync(provider, allowedCtx, endpointName);
        allowedExecuted.Should().BeTrue();
    }

    private static DefaultHttpContext CreateEasyAuthContext(string path, string userDetails, string[] roles)
    {
        var claims = new List<object>
        {
            new { typ = "preferred_username", val = userDetails },
            new { typ = "name", val = userDetails },
            new { typ = "oid", val = "oid-123" },
            new { typ = "tid", val = AllowedTenantId }
        };
        foreach (var role in roles)
        {
            claims.Add(new { typ = "roles", val = role });
        }

        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            auth_typ = "aad",
            name_typ = "name",
            role_typ = "roles",
            userDetails,
            claims
        })));

        var ctx = new DefaultHttpContext();
        ctx.Request.Method = HttpMethods.Get;
        ctx.Request.Path = path;
        ctx.Request.Headers[EasyAuthPrincipalParser.ClientPrincipalHeader] = encoded;
        ctx.Response.Body = new MemoryStream();
        return ctx;
    }

    private static async Task<bool> InvokeAdminAuthAsync(
        ServiceProvider provider,
        HttpContext httpContext,
        string endpointName)
    {
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        httpContext.RequestServices ??= sp;

        var metadata = sp.GetRequiredService<IFunctionAuthMetadataResolver>().ResolveByFunctionName(endpointName);
        var middleware = new AdminAuthMiddleware(
            sp.GetRequiredService<IOptions<AdminAuthOptions>>(),
            NullLogger<AdminAuthMiddleware>.Instance,
            sp.GetRequiredService<IFunctionAuthMetadataResolver>(),
            sp.GetRequiredService<IHostEnvironment>(),
            sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<IRuntimeOptionsValidator<AdminAuthOptions>>());

        var executed = false;
        await middleware.InvokeHttpAsync(
            httpContext,
            () =>
            {
                executed = true;
                return Task.CompletedTask;
            },
            new UserContext(),
            metadata,
            sp.GetRequiredService<RazorComponentRenderer>());
        return executed;
    }
}
