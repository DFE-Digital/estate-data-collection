using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application;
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
using EstateDataCollection.Infrastructure;
using EstateDataCollection.Tests.Common.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace EstateDataCollection.Tests.Integration.Auth;

public sealed class AdminAuthPipelineIntegrationTests
{
    private const string AdminAudience = "api://edc-admin";
    private const string AllowedTenantId = "9c7d9dd3-840c-4b3f-818e-552865082e16";

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static ServiceProvider BuildAdminPipelineProvider(
        TestOidcIdentityProvider idp,
        Dictionary<string, string?>? extraConfig = null,
        bool includeAuthConfig = true)
    {
        var values = new Dictionary<string, string?>
        {
            ["AzureWebJobsStorage"] = "UseDevelopmentStorage=true",
            ["BlobSchemaRegistry:ContainerName"] = "schemas",
            ["BlobSchemaRegistry:DraftContainerName"] = "draft-schemas",
            ["BlobSubmissionRepository:PayloadContainerName"] = "payloads",
            ["BlobSubmissionRepository:ProcessedContainerName"] = "processed"
        };

        if (includeAuthConfig)
        {
            values["WEBSITE_AUTH_ENABLED"] = "True";
            values["Security:AdminAuth:Mode"] = nameof(AdminAuthMode.EasyAuth);
            values["Security:AdminAuth:AllowedTenantIds:0"] = AllowedTenantId;
            values["Security:AdminAuth:AutomationJwt:Issuer"] = idp.Issuer;
            values["Security:AdminAuth:AutomationJwt:Audience"] = AdminAudience;
            values["Security:AdminAuth:AutomationJwt:OidcDiscoveryUrl"] = idp.DiscoveryUrl;
        }

        if (extraConfig is not null)
        {
            foreach (var (key, value) in extraConfig)
            {
                values[key] = value;
            }
        }

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(Environments.Production));
        services.AddFunctions(typeof(GetAdminSchemasEndpoint).Assembly);
        services.Replace(ServiceDescriptor.Singleton<IOidcConfigurationManagerProvider>(
            new OidcConfigurationManagerProvider(idp.MessageHandler)));
        services.TryAddSingleton<IJwtAuthPolicy, AdminJwtAuthPolicy>();
        services.AddScoped<RazorComponentRenderer>();
        services.AddApplication();
        services.AddDomain();
        services.AddInfrastructure(config);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    private static async Task<(bool EndpointExecuted, UserContext User)> RunPipelineAsync(
        ServiceProvider provider,
        HttpContext httpContext,
        string endpointName)
    {
        using var scope = provider.CreateScope();
        var scopedServices = scope.ServiceProvider;
        httpContext.RequestServices ??= scopedServices;

        var metadata = scopedServices.GetRequiredService<IFunctionAuthMetadataResolver>().ResolveByFunctionName(endpointName);
        var headersMiddleware = new AdminSecurityHeadersMiddleware(
            scopedServices.GetRequiredService<IOptions<AdminAuthOptions>>(),
            NullLogger<AdminSecurityHeadersMiddleware>.Instance);

        var jwtMiddleware = new JwtAuthMiddleware(
            scopedServices.GetRequiredService<IOidcConfigurationManagerProvider>(),
            NullLogger<JwtAuthMiddleware>.Instance,
            scopedServices.GetRequiredService<IJwtAuthPolicy>(),
            scopedServices.GetRequiredService<IFunctionAuthMetadataResolver>());

        var adminAuthMiddleware = new AdminAuthMiddleware(
            scopedServices.GetRequiredService<IOptions<AdminAuthOptions>>(),
            NullLogger<AdminAuthMiddleware>.Instance,
            scopedServices.GetRequiredService<IFunctionAuthMetadataResolver>(),
            scopedServices.GetRequiredService<IHostEnvironment>(),
            scopedServices.GetRequiredService<IConfiguration>(),
            scopedServices.GetRequiredService<IRuntimeOptionsValidator<AdminAuthOptions>>());

        var renderer = scopedServices.GetRequiredService<RazorComponentRenderer>();
        var user = new UserContext();
        var endpointExecuted = false;

        await headersMiddleware.InvokeHttpAsync(
            httpContext,
            () => jwtMiddleware.InvokeHttpAsync(
                httpContext,
                () => adminAuthMiddleware.InvokeHttpAsync(
                    httpContext,
                    () =>
                    {
                        endpointExecuted = true;
                        return Task.CompletedTask;
                    },
                    user,
                    metadata,
                    renderer),
                metadata));

        return (endpointExecuted, user);
    }

    private static string EncodeEasyAuthPrincipal(
        string userDetails,
        string[] roles,
        string oid,
        string tid)
    {
        var claims = new List<object>
        {
            new { typ = "preferred_username", val = userDetails },
            new { typ = "name", val = userDetails },
            new { typ = "oid", val = oid },
            new { typ = "tid", val = tid }
        };

        foreach (var role in roles)
        {
            claims.Add(new { typ = "roles", val = role });
        }

        var payload = JsonSerializer.Serialize(new
        {
            auth_typ = "aad",
            name_typ = "name",
            role_typ = "roles",
            userDetails,
            claims
        });

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(payload));
    }

    [Fact]
    public async Task AdminApi_Without_Bearer_Token_Should_Return_401()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildAdminPipelineProvider(idp);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/contracts";
        context.Response.Body = new MemoryStream();

        var (executed, user) = await RunPipelineAsync(provider, context, GetAdminSchemasEndpoint.EndpointName);

        executed.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        context.Response.Headers["Cache-Control"].ToString().Should().Contain("no-store");
        user.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public async Task AdminApi_With_Valid_Jwt_But_Wrong_TenantId_Should_Return_403()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildAdminPipelineProvider(idp);

        var token = idp.IssueToken(
            audience: AdminAudience,
            claims:
            [
                new Claim("oid", "sp-oid-foreign"),
                new Claim("tid", "00000000-0000-0000-0000-000000000001"),
                new Claim("roles", "Edc.Admin.Automation")
            ]);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/contracts";
        context.Request.Headers.Authorization = $"Bearer {token}";
        context.Response.Body = new MemoryStream();

        var (executed, _) = await RunPipelineAsync(provider, context, GetAdminSchemasEndpoint.EndpointName);

        executed.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task AdminApi_With_Valid_Jwt_But_Operator_Role_Only_Should_Return_403()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildAdminPipelineProvider(idp);

        var token = idp.IssueToken(
            audience: AdminAudience,
            claims:
            [
                new Claim("oid", "user-oid-operator"),
                new Claim("tid", AllowedTenantId),
                new Claim("roles", "Edc.Admin.Operator")
            ]);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/contracts/verify";
        context.Request.Headers.Authorization = $"Bearer {token}";
        context.Response.Body = new MemoryStream();

        var (executed, _) = await RunPipelineAsync(provider, context, PostVerifySchemaEndpoint.EndpointName);

        executed.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task AdminApi_With_Valid_Automation_Jwt_Should_Succeed_And_Populate_UserContext()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildAdminPipelineProvider(idp);

        var token = idp.IssueToken(
            audience: AdminAudience,
            claims:
            [
                new Claim("oid", "sp-oid-github-cd"),
                new Claim("tid", AllowedTenantId),
                new Claim("name", "GitHub Actions Schema Publisher"),
                new Claim("roles", "Edc.Admin.Automation")
            ]);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/contracts/tests/run";
        context.Request.Headers.Authorization = $"Bearer {token}";
        context.Response.Body = new MemoryStream();

        var (executed, user) = await RunPipelineAsync(provider, context, PostRunSchemaTestsEndpoint.EndpointName);

        executed.Should().BeTrue();
        user.IsAuthenticated.Should().BeTrue();
        user.UserId.Should().Be("sp-oid-github-cd");
        user.TenantId.Should().Be(AllowedTenantId);
        user.HasRole("Edc.Admin.Automation").Should().BeTrue();
        context.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
        context.Response.Headers["Cache-Control"].ToString().Should().Contain("no-store");
    }

    [Fact]
    public async Task AdminApi_With_Mapped_EntraGroupGuid_In_Bearer_Jwt_Should_Succeed()
    {
        const string automationGroupGuid = "3b8e9a41-6b02-4a4c-a5e1-112233445566";
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildAdminPipelineProvider(
            idp,
            new Dictionary<string, string?>
            {
                [$"Security:AdminAuth:RoleMappings:{AdminRoleKeys.Automation}"] = automationGroupGuid
            });

        var token = idp.IssueToken(
            audience: AdminAudience,
            claims:
            [
                new Claim("oid", "sp-oid-group-cd"),
                new Claim("tid", AllowedTenantId),
                new Claim("groups", automationGroupGuid)
            ]);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/contracts";
        context.Request.Headers.Authorization = $"Bearer {token}";
        context.Response.Body = new MemoryStream();

        var (executed, user) = await RunPipelineAsync(provider, context, GetAdminSchemasEndpoint.EndpointName);

        executed.Should().BeTrue();
        user.IsAuthenticated.Should().BeTrue();
        user.HasRole(automationGroupGuid).Should().BeTrue();
    }

    [Fact]
    public async Task AdminUi_Post_With_EasyAuth_And_SameOrigin_Should_Succeed_With_SecurityHeaders()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildAdminPipelineProvider(idp);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("admin.edc.education.gov.uk");
        context.Request.Path = "/manage/workbench/verify";
        context.Request.Headers["Origin"] = "https://admin.edc.education.gov.uk";
        context.Request.Headers["Sec-Fetch-Site"] = "same-origin";
        context.Request.Headers[EasyAuthPrincipalParser.ClientPrincipalHeader] =
            EncodeEasyAuthPrincipal("jane.operator@education.gov.uk", ["Edc.Admin.Operator"], "oid-jane", AllowedTenantId);

        var (executed, user) = await RunPipelineAsync(provider, context, PostWorkbenchVerifyEndpoint.EndpointName);

        executed.Should().BeTrue();
        user.IsAuthenticated.Should().BeTrue();
        user.UserId.Should().Be("oid-jane");
        context.Response.Headers["Content-Security-Policy"].ToString().Should().Contain("frame-ancestors 'none'");
        context.Response.Headers["X-Frame-Options"].ToString().Should().Be("DENY");
        idp.DiscoveryFetchCount.Should().Be(0);
    }

    [Fact]
    public async Task AdminUi_Post_With_CrossOrigin_Should_Be_Blocked_403_Before_Endpoint()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildAdminPipelineProvider(idp);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("admin.edc.education.gov.uk");
        context.Request.Path = "/manage/workbench/verify";
        context.Request.Headers["Origin"] = "https://attacker.example";
        context.Request.Headers[EasyAuthPrincipalParser.ClientPrincipalHeader] =
            EncodeEasyAuthPrincipal("jane.operator@education.gov.uk", ["Edc.Admin.Operator"], "oid-jane", AllowedTenantId);
        context.Response.Body = new MemoryStream();

        var (executed, _) = await RunPipelineAsync(provider, context, PostWorkbenchVerifyEndpoint.EndpointName);

        executed.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task AdminUi_SignedOut_Page_Should_Be_Accessible_Anonymously_With_SecurityHeaders()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildAdminPipelineProvider(idp);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/manage/signed-out";
        context.Response.Body = new MemoryStream();

        var (executed, user) = await RunPipelineAsync(provider, context, GetSignedOutPage.EndpointName);

        executed.Should().BeTrue();
        user.IsAuthenticated.Should().BeFalse();
        context.Response.Headers["Content-Security-Policy"].ToString().Should().Contain("frame-ancestors 'none'");
        context.Response.Headers["X-Frame-Options"].ToString().Should().Be("DENY");
    }

    [Fact]
    public async Task AdminUi_Get_Without_OperatorRole_Should_Render_Branded_403_AccessDeniedPage()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildAdminPipelineProvider(idp);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/manage";
        context.Request.Headers[EasyAuthPrincipalParser.ClientPrincipalHeader] =
            EncodeEasyAuthPrincipal("staff.without.role@education.gov.uk", ["Some.Other.Role"], "oid-other", AllowedTenantId);
        context.Response.Body = new MemoryStream();

        var (executed, _) = await RunPipelineAsync(provider, context, GetDashboardPage.EndpointName);

        executed.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        context.Response.ContentType.Should().Be("text/html; charset=utf-8");

        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        var html = await reader.ReadToEndAsync();
        html.Should().Contain("You do not have permission to access this service");
        html.Should().Contain("staff.without.role@education.gov.uk");
        html.Should().Contain("Sign out and switch account");
        html.Should().Contain("/.auth/logout?post_logout_redirect_uri=%2Fmanage%2Fsigned-out");
    }

    [Fact]
    public async Task AdminHost_In_Production_Without_AuthConfig_Should_Allow_Anonymous_And_Fail_Closed_503_On_Ui_And_Api()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildAdminPipelineProvider(idp, includeAuthConfig: false);

        // Anonymous route still works when auth is not yet configured
        var signedOutContext = new DefaultHttpContext();
        signedOutContext.Request.Method = HttpMethods.Get;
        signedOutContext.Request.Path = "/manage/signed-out";
        signedOutContext.Response.Body = new MemoryStream();
        var (signedOutExecuted, _) = await RunPipelineAsync(provider, signedOutContext, GetSignedOutPage.EndpointName);
        signedOutExecuted.Should().BeTrue();

        // Protected Admin UI route fails closed with branded 503 HTML page
        var uiContext = new DefaultHttpContext();
        uiContext.Request.Method = HttpMethods.Get;
        uiContext.Request.Path = "/manage";
        uiContext.Response.Body = new MemoryStream();
        var (uiExecuted, _) = await RunPipelineAsync(provider, uiContext, GetDashboardPage.EndpointName);

        uiExecuted.Should().BeFalse();
        uiContext.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        uiContext.Response.ContentType.Should().Be("text/html; charset=utf-8");
        uiContext.Response.Body.Position = 0;
        using (var uiReader = new StreamReader(uiContext.Response.Body))
        {
            var html = await uiReader.ReadToEndAsync();
            html.Should().Contain("Authentication is not configured");
            html.Should().Contain("platform or infrastructure team");
            html.Should().NotContain("Admin Operator");
        }

        // Protected Admin API route fails closed with 503 Auth.ConfigurationError problem+json
        var apiContext = new DefaultHttpContext();
        apiContext.Request.Method = HttpMethods.Get;
        apiContext.Request.Path = "/api/contracts";
        apiContext.Response.Body = new MemoryStream();
        var (apiExecuted, _) = await RunPipelineAsync(provider, apiContext, GetAdminSchemasEndpoint.EndpointName);

        apiExecuted.Should().BeFalse();
        apiContext.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        apiContext.Response.ContentType.Should().Contain("application/problem+json");
        apiContext.Response.Body.Position = 0;
        using (var apiReader = new StreamReader(apiContext.Response.Body))
        {
            var body = await apiReader.ReadToEndAsync();
            body.Should().Contain("Auth.ConfigurationError");
        }
    }
}
