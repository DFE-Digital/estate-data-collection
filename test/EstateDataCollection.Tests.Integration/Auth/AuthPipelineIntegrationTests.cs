using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using EstateDataCollection.Application;
using EstateDataCollection.AzureFunctions.Public.Middleware;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.AzureFunctions.Public.Routes;
using EstateDataCollection.AzureFunctions.Public.Security;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web;
using EstateDataCollection.Common.Web.Middleware;
using EstateDataCollection.Common.Web.Models.Results;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Common.Web.Security.Interfaces;
using EstateDataCollection.Domain;
using EstateDataCollection.Infrastructure;
using EstateDataCollection.Tests.Common.Auth;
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

namespace EstateDataCollection.Tests.Integration.Auth;

public sealed class AuthPipelineIntegrationTests
{
    private const string PublicAudience = "api://edc-public";

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static ServiceProvider BuildPublicPipelineProvider(
        TestOidcIdentityProvider idp,
        PublicAuthMode? mode,
        Dictionary<string, string?>? extraConfig = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["AzureWebJobsStorage"] = "UseDevelopmentStorage=true",
            ["BlobSchemaRegistry:ContainerName"] = "schemas",
            ["BlobSchemaRegistry:DraftContainerName"] = "draft-schemas",
            ["BlobSubmissionRepository:PayloadContainerName"] = "payloads",
            ["BlobSubmissionRepository:ProcessedContainerName"] = "processed"
        };

        if (mode.HasValue)
        {
            values["Security:PublicAuth:Mode"] = mode.Value.ToString();
            values["Security:PublicAuth:Issuer"] = idp.Issuer;
            values["Security:PublicAuth:Audience"] = PublicAudience;
            values["Security:PublicAuth:OidcDiscoveryUrl"] = idp.DiscoveryUrl;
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
        services.AddFunctions(typeof(GetSchemasEndpoint).Assembly);
        services.Replace(ServiceDescriptor.Singleton<IOidcConfigurationManagerProvider>(
            new OidcConfigurationManagerProvider(idp.MessageHandler)));
        services.TryAddSingleton<IJwtAuthPolicy, PublicJwtAuthPolicy>();
        services.AddApplication();
        services.AddDomain();
        services.AddInfrastructure(config);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    private static async Task<(bool EndpointExecuted, ActorContext Actor)> RunPipelineAsync(
        ServiceProvider provider,
        HttpContext httpContext,
        string endpointName)
    {
        var metadata = provider.GetRequiredService<IFunctionAuthMetadataResolver>().ResolveByFunctionName(endpointName);
        var jwtMiddleware = new JwtAuthMiddleware(
            provider.GetRequiredService<IOidcConfigurationManagerProvider>(),
            NullLogger<JwtAuthMiddleware>.Instance,
            provider.GetRequiredService<IJwtAuthPolicy>(),
            provider.GetRequiredService<IFunctionAuthMetadataResolver>());

        var actorMiddleware = new ActorContextMiddleware(
            provider.GetRequiredService<IOptions<PublicAuthOptions>>(),
            NullLogger<ActorContextMiddleware>.Instance,
            provider.GetRequiredService<IFunctionAuthMetadataResolver>(),
            provider.GetRequiredService<IHostEnvironment>(),
            provider.GetRequiredService<IRuntimeOptionsValidator<PublicAuthOptions>>());

        var actor = new ActorContext();
        var endpointExecuted = false;

        await jwtMiddleware.InvokeHttpAsync(
            httpContext,
            () => actorMiddleware.InvokeHttpAsync(
                httpContext,
                () =>
                {
                    endpointExecuted = true;
                    return Task.CompletedTask;
                },
                actor,
                metadata),
            metadata);

        return (endpointExecuted, actor);
    }

    [Fact]
    public async Task SubscriptionKeyOrOAuth2_With_Valid_Rsa_Jwt_And_SubscriptionHeaders_Should_Prioritise_OAuth2_And_Flag_Mechanic()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildPublicPipelineProvider(
            idp,
            PublicAuthMode.SubscriptionKeyOrOAuth2,
            new Dictionary<string, string?>
            {
                ["Security:PublicAuth:RequiredRoles:0"] = "Edc.Public.Consume",
                ["Security:PublicAuth:ActorNameMap:oauth-app-01"] = "Surveyor Portal (OAuth Mapped)"
            });

        var token = idp.IssueToken(
            audience: PublicAudience,
            claims:
            [
                new Claim("azp", "oauth-app-01"),
                new Claim("name", "Raw Token App Name"),
                new Claim("roles", "Edc.Public.Consume")
            ]);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/contracts";
        httpContext.Request.Headers.Authorization = $"Bearer {token}";
        httpContext.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-legacy-99";
        httpContext.Request.Headers["X-FaUAPI-Subscription-Name"] = "Legacy Subscription Org";
        httpContext.Response.Body = new MemoryStream();

        var (executed, actor) = await RunPipelineAsync(provider, httpContext, GetSchemasEndpoint.EndpointName);

        executed.Should().BeTrue();
        actor.IsAuthenticated.Should().BeTrue();
        actor.AuthenticationType.Should().Be("FaUApiOAuth2+SubscriptionKey");
        actor.ActorId.Should().Be("oauth-app-01");
        actor.ActorName.Should().Be("Surveyor Portal (OAuth Mapped)");
        actor.Metadata["authMechanic"].Should().Be("OAuth2");
        actor.Metadata["oauthPresent"].Should().Be("true");
        actor.Metadata["subscriptionPresent"].Should().Be("true");
        actor.Metadata["oauthClientId"].Should().Be("oauth-app-01");
    }

    [Fact]
    public async Task SubscriptionKeyOrOAuth2_With_SubscriptionHeaders_Only_Should_Authenticate_And_Flag_SubscriptionKey()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildPublicPipelineProvider(idp, PublicAuthMode.SubscriptionKeyOrOAuth2);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/contracts";
        httpContext.Request.Headers["Ocp-Apim-Subscription-Key"] = "sub-key-secret-value";
        httpContext.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-surveyor-77";
        httpContext.Request.Headers["X-FaUAPI-Subscription-Name"] = "Acme Estate Surveyors";
        httpContext.Response.Body = new MemoryStream();

        var (executed, actor) = await RunPipelineAsync(provider, httpContext, GetSchemasEndpoint.EndpointName);

        executed.Should().BeTrue();
        actor.IsAuthenticated.Should().BeTrue();
        actor.AuthenticationType.Should().Be("FaUApiSubscriptionKey");
        actor.ActorId.Should().Be("sub-surveyor-77");
        actor.ActorName.Should().Be("Acme Estate Surveyors");
        actor.Metadata["authMechanic"].Should().Be("SubscriptionKey");
        actor.Metadata["oauthPresent"].Should().Be("false");
        actor.Metadata["subscriptionPresent"].Should().Be("true");
        idp.DiscoveryFetchCount.Should().Be(0); // Subscription-key-only requests do not hit OIDC endpoint
    }

    [Fact]
    public async Task SubscriptionKeyOrOAuth2_With_Invalid_Bearer_And_Valid_SubscriptionKey_Should_Return_401_Without_Fallback()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildPublicPipelineProvider(idp, PublicAuthMode.SubscriptionKeyOrOAuth2);

        var badToken = idp.IssueToken(audience: "api://wrong-audience");

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/contracts";
        httpContext.Request.Headers.Authorization = $"Bearer {badToken}";
        httpContext.Request.Headers["Ocp-Apim-Subscription-Key"] = "sub-key-secret-value";
        httpContext.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-surveyor-77";
        httpContext.Response.Body = new MemoryStream();

        var (executed, actor) = await RunPipelineAsync(provider, httpContext, GetSchemasEndpoint.EndpointName);

        executed.Should().BeFalse();
        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        actor.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public async Task OAuth2_Mode_Should_Ignore_Spoofed_Gateway_Headers_And_Flag_OAuth2_Only()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildPublicPipelineProvider(idp, PublicAuthMode.OAuth2);

        var token = idp.IssueToken(
            audience: PublicAudience,
            claims:
            [
                new Claim("azp", "pure-oauth-client"),
                new Claim("name", "Pure OAuth Consumer")
            ]);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/contracts";
        httpContext.Request.Headers.Authorization = $"Bearer {token}";
        httpContext.Request.Headers["X-FaUAPI-Subscription-Id"] = "spoofed-sub";
        httpContext.Request.Headers["X-FaUAPI-Subscription-Name"] = "Spoofed Org";
        httpContext.Request.Headers["X-FaUAPI-Client-Id"] = "spoofed-client";
        httpContext.Response.Body = new MemoryStream();

        var (executed, actor) = await RunPipelineAsync(provider, httpContext, GetSchemasEndpoint.EndpointName);

        executed.Should().BeTrue();
        actor.IsAuthenticated.Should().BeTrue();
        actor.AuthenticationType.Should().Be("FaUApiOAuth2");
        actor.ActorId.Should().Be("pure-oauth-client");
        actor.ActorName.Should().Be("Pure OAuth Consumer");
        actor.SubscriptionId.Should().BeNull();
        actor.Metadata["authMechanic"].Should().Be("OAuth2");
        actor.Metadata["oauthPresent"].Should().Be("true");
        actor.Metadata["subscriptionPresent"].Should().Be("false");
    }

    [Fact]
    public async Task OAuth2AndSubscriptionKey_Mode_Should_Require_Both_Validated_Jwt_And_Subscription_Factor()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildPublicPipelineProvider(idp, PublicAuthMode.OAuth2AndSubscriptionKey);

        var token = idp.IssueToken(
            audience: PublicAudience,
            claims: [new Claim("azp", "dual-factor-client")]);

        // Only OAuth2 without subscription credentials -> rejected 401 by ActorContextMiddleware
        var singleFactorContext = new DefaultHttpContext();
        singleFactorContext.Request.Path = "/api/contracts";
        singleFactorContext.Request.Headers.Authorization = $"Bearer {token}";
        singleFactorContext.Response.Body = new MemoryStream();

        var (singleExecuted, _) = await RunPipelineAsync(provider, singleFactorContext, GetSchemasEndpoint.EndpointName);
        singleExecuted.Should().BeFalse();
        singleFactorContext.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);

        // Both OAuth2 + Subscription Key -> succeeds with OAuth2 flagged as primary mechanic
        var dualFactorContext = new DefaultHttpContext();
        dualFactorContext.Request.Path = "/api/contracts";
        dualFactorContext.Request.Headers.Authorization = $"Bearer {token}";
        dualFactorContext.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-dual-01";
        dualFactorContext.Response.Body = new MemoryStream();

        var (dualExecuted, dualActor) = await RunPipelineAsync(provider, dualFactorContext, GetSchemasEndpoint.EndpointName);
        dualExecuted.Should().BeTrue();
        dualActor.IsAuthenticated.Should().BeTrue();
        dualActor.AuthenticationType.Should().Be("FaUApiOAuth2+SubscriptionKey");
        dualActor.Metadata["authMechanic"].Should().Be("OAuth2");
        dualActor.Metadata["oauthPresent"].Should().Be("true");
        dualActor.Metadata["subscriptionPresent"].Should().Be("true");
    }

    [Fact]
    public async Task AllowAnonymous_Endpoint_Should_Bypass_Both_Jwt_And_Actor_Middlewares()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildPublicPipelineProvider(idp, PublicAuthMode.OAuth2);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/about";

        var (executed, actor) = await RunPipelineAsync(provider, httpContext, GetVersionAboutEndpoint.EndpointName);

        executed.Should().BeTrue();
        actor.IsAuthenticated.Should().BeFalse();
        actor.AuthenticationType.Should().Be("Anonymous");
    }

    [Fact]
    public async Task About_Endpoint_Should_Omit_Actor_Fields_When_Anonymous_And_Include_Flattened_Details_When_Authenticated()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildPublicPipelineProvider(
            idp,
            PublicAuthMode.SubscriptionKeyOrOAuth2,
            new Dictionary<string, string?>
            {
                ["Security:PublicAuth:ActorNameMap:oauth-about-client"] = "Diagnostics Surveyor App"
            });

        // 1. Anonymous request -> actor fields are null and omitted from JSON
        var anonContext = new DefaultHttpContext();
        anonContext.Request.Path = "/api/about";
        var (anonExecuted, anonActor) = await RunPipelineAsync(provider, anonContext, GetVersionAboutEndpoint.EndpointName);
        anonExecuted.Should().BeTrue();

        var anonEndpoint = new GetVersionAboutEndpoint(actorContext: anonActor);
        var anonResult = await anonEndpoint.HandleAsync(anonContext.Request) as ObjectResult;
        anonResult.Should().NotBeNull();
        anonResult!.StatusCode.Should().Be(StatusCodes.Status200OK);
        var anonPayload = anonResult.Value.Should().BeOfType<ApiResponse<GetVersionAboutEndpoint.VersionAboutPayload>>().Subject.Data!;
        anonPayload.Actor.Should().BeNull();
        var anonJson = JsonSerializer.Serialize(anonPayload);
        anonJson.Should().NotContain("ActorId");
        anonJson.Should().NotContain("AuthenticationType");

        // 2. OAuth2 Bearer request -> flattened actor fields populated with roles/scopes & Cache-Control: no-store
        var token = idp.IssueToken(
            audience: PublicAudience,
            claims:
            [
                new Claim("azp", "oauth-about-client"),
                new Claim("roles", "Edc.Public.Consume"),
                new Claim("scp", "edc.read edc.submit")
            ]);

        var oauthContext = new DefaultHttpContext();
        oauthContext.Request.Path = "/api/about";
        oauthContext.Request.Headers.Authorization = $"Bearer {token}";
        var (oauthExecuted, oauthActor) = await RunPipelineAsync(provider, oauthContext, GetVersionAboutEndpoint.EndpointName);
        oauthExecuted.Should().BeTrue();

        var oauthEndpoint = new GetVersionAboutEndpoint(actorContext: oauthActor);
        var oauthResult = await oauthEndpoint.HandleAsync(oauthContext.Request) as ObjectResult;
        var oauthPayload = oauthResult!.Value.Should().BeOfType<ApiResponse<GetVersionAboutEndpoint.VersionAboutPayload>>().Subject.Data!;
        oauthPayload.Actor.Should().NotBeNull();
        oauthPayload.Actor.ActorId.Should().Be("oauth-about-client");
        oauthPayload.Actor.ActorName.Should().Be("Diagnostics Surveyor App");
        oauthPayload.Actor.AuthenticationType.Should().Be("FaUApiOAuth2");
        oauthPayload.Actor.AuthMechanic.Should().Be("OAuth2");
        oauthPayload.Actor.Roles.Should().Equal("Edc.Public.Consume");
        oauthPayload.Actor.Scopes.Should().Equal("edc.read", "edc.submit");
        oauthContext.Response.Headers.CacheControl.ToString().Should().Be("no-store");

        // 3. Subscription Key request -> flattened actor fields populated without OAuth roles/scopes
        var subContext = new DefaultHttpContext();
        subContext.Request.Path = "/api/about";
        subContext.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-about-01";
        subContext.Request.Headers["X-FaUAPI-Subscription-Name"] = "Surveyor Co";
        var (subExecuted, subActor) = await RunPipelineAsync(provider, subContext, GetVersionAboutEndpoint.EndpointName);
        subExecuted.Should().BeTrue();

        var subEndpoint = new GetVersionAboutEndpoint(actorContext: subActor);
        var subResult = await subEndpoint.HandleAsync(subContext.Request) as ObjectResult;
        var subPayload = subResult!.Value.Should().BeOfType<ApiResponse<GetVersionAboutEndpoint.VersionAboutPayload>>().Subject.Data!;
        subPayload.Actor.Should().NotBeNull();
        subPayload.Actor.ActorId.Should().Be("sub-about-01");
        subPayload.Actor.ActorName.Should().Be("Surveyor Co");
        subPayload.Actor.AuthenticationType.Should().Be("FaUApiSubscriptionKey");
        subPayload.Actor.AuthMechanic.Should().Be("SubscriptionKey");
        subPayload.Actor.SubscriptionId.Should().Be("sub-about-01");
        subPayload.Actor.SubscriptionName.Should().Be("Surveyor Co");
        subPayload.Actor.Roles.Should().BeNull();
        subPayload.Actor.Scopes.Should().BeNull();

        // 4. Invalid Bearer token -> still 200 OK without actor fields
        var invalidContext = new DefaultHttpContext();
        invalidContext.Request.Path = "/api/about";
        invalidContext.Request.Headers.Authorization = $"Bearer {idp.IssueToken(audience: "api://wrong-audience")}";
        var (invalidExecuted, invalidActor) = await RunPipelineAsync(provider, invalidContext, GetVersionAboutEndpoint.EndpointName);
        invalidExecuted.Should().BeTrue();

        var invalidEndpoint = new GetVersionAboutEndpoint(actorContext: invalidActor);
        var invalidResult = await invalidEndpoint.HandleAsync(invalidContext.Request) as ObjectResult;
        var invalidPayload = invalidResult!.Value.Should().BeOfType<ApiResponse<GetVersionAboutEndpoint.VersionAboutPayload>>().Subject.Data!;
        invalidPayload.Actor.Should().BeNull();
    }

    [Fact]
    public async Task PublicHost_In_Production_Without_AuthConfig_Should_Allow_Anonymous_And_Fail_Closed_503_On_Protected_Routes()
    {
        using var idp = new TestOidcIdentityProvider();
        using var provider = BuildPublicPipelineProvider(idp, mode: null);

        // Anonymous route still works when auth is not yet configured
        var aboutContext = new DefaultHttpContext();
        aboutContext.Request.Path = "/api/about";
        var (aboutExecuted, _) = await RunPipelineAsync(provider, aboutContext, GetVersionAboutEndpoint.EndpointName);
        aboutExecuted.Should().BeTrue();

        // Protected route fails closed with 503 Auth.ConfigurationError
        var schemasContext = new DefaultHttpContext();
        schemasContext.Request.Method = HttpMethods.Get;
        schemasContext.Request.Path = "/api/contracts";
        schemasContext.Response.Body = new MemoryStream();

        var (schemasExecuted, _) = await RunPipelineAsync(provider, schemasContext, GetSchemasEndpoint.EndpointName);

        schemasExecuted.Should().BeFalse();
        schemasContext.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        schemasContext.Response.ContentType.Should().Contain("application/problem+json");

        schemasContext.Response.Body.Position = 0;
        using var reader = new StreamReader(schemasContext.Response.Body);
        var body = await reader.ReadToEndAsync();
        body.Should().Contain("Auth.ConfigurationError");
    }
}
