using System.Security.Claims;
using AwesomeAssertions;
using EstateDataCollection.AzureFunctions.Public.Middleware;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.AzureFunctions.Public.Routes;
using EstateDataCollection.AzureFunctions.Public.Security;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using msOptions = Microsoft.Extensions.Options.Options;

namespace EstateDataCollection.Tests.Unit.Public;

public sealed class ActorContextMiddlewareTests
{
    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static readonly FunctionAuthMetadataResolver PublicMetadataResolver =
        new(typeof(GetSchemasEndpoint).Assembly);

    private static ActorContextMiddleware CreateMiddleware(
        PublicAuthOptions? options = null,
        IHostEnvironment? hostEnvironment = null)
    {
        return new ActorContextMiddleware(
            msOptions.Create(options ?? new PublicAuthOptions { Mode = PublicAuthMode.SubscriptionKeyOrOAuth2 }),
            NullLogger<ActorContextMiddleware>.Instance,
            PublicMetadataResolver,
            hostEnvironment);
    }

    [Fact]
    public async Task InvokeHttpAsync_When_Disabled_Should_Pass_Through_And_Still_Resolve_FaUApi_Actor()
    {
        var middleware = CreateMiddleware(new PublicAuthOptions { Mode = PublicAuthMode.Disabled });
        var actorContext = new ActorContext();
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/submissions/cdc_survey";
        context.Request.Headers["Ocp-Apim-Subscription-Key"] = "super-secret-raw-subscription-key";
        context.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-acme-01";
        context.Request.Headers["X-FaUAPI-Subscription-Name"] = "Acme Estate Surveyors";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, actorContext);

        nextCalled.Should().BeTrue();
        actorContext.IsAuthenticated.Should().BeTrue();
        actorContext.ActorId.Should().Be("sub-acme-01");
        actorContext.ActorName.Should().Be("Acme Estate Surveyors");
        actorContext.SubscriptionId.Should().Be("sub-acme-01");
        actorContext.SubscriptionName.Should().Be("Acme Estate Surveyors");
        actorContext.AuthenticationType.Should().Be("FaUApiSubscriptionKey");
        actorContext.Metadata["authMechanic"].Should().Be("SubscriptionKey");
        actorContext.AuditActorDisplay.Should().Be("Acme Estate Surveyors (sub-acme-01)");
        actorContext.Metadata.Should().ContainKey("keyFingerprint");
        actorContext.Metadata["keyFingerprint"].Should().StartWith("fauapi-key:");
        actorContext.Metadata.Values.Should().NotContain(v => v.Contains("super-secret-raw-subscription-key", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InvokeHttpAsync_When_Enabled_With_Raw_SubscriptionKey_Only_Should_Use_NonReversible_Fingerprint()
    {
        const string rawKey = "fauapi-raw-secret-key-999";
        var fingerprint = FaUApiActorResolver.ComputeKeyFingerprint(rawKey);

        var middleware = CreateMiddleware(new PublicAuthOptions
        {
            Enabled = true,
            SubscriptionKeySurveyorMap = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [fingerprint] = "DfE Pilot Surveyor A"
            }
        });

        var actorContext = new ActorContext();
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.Headers["Ocp-Apim-Subscription-Key"] = rawKey;

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, actorContext);

        nextCalled.Should().BeTrue();
        actorContext.IsAuthenticated.Should().BeTrue();
        actorContext.ActorId.Should().Be(fingerprint);
        actorContext.ActorName.Should().Be("DfE Pilot Surveyor A");
        actorContext.Metadata["authMechanic"].Should().Be("SubscriptionKey");
        actorContext.AuditActorDisplay.Should().Be($"DfE Pilot Surveyor A ({fingerprint})");
        actorContext.AuditActorDisplay.Should().NotContain(rawKey);
    }

    [Theory]
    [InlineData(GetVersionAboutEndpoint.EndpointName)]
    [InlineData(GetOpenApiJsonEndpoint.EndpointName)]
    [InlineData(GetOpenApiYamlEndpoint.EndpointName)]
    [InlineData(GetScalarDocsEndpoint.EndpointName)]
    public async Task InvokeHttpAsync_AllowAnonymous_Attribute_Should_Bypass_Actor_Enforcement(string endpointName)
    {
        var metadata = PublicMetadataResolver.ResolveByFunctionName(endpointName);
        metadata.AllowAnonymous.Should().BeTrue();

        var middleware = CreateMiddleware(new PublicAuthOptions { Enabled = true, RequireActorOnAuthenticatedRoutes = true });
        var actorContext = new ActorContext();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, actorContext, metadata);

        nextCalled.Should().BeTrue();
        actorContext.IsAuthenticated.Should().BeFalse();
        actorContext.AuthenticationType.Should().Be("Anonymous");
    }

    [Theory]
    [InlineData(GetSchemasEndpoint.EndpointName)]
    [InlineData(PostCreateSubmissionEndpoint.EndpointName)]
    public async Task InvokeHttpAsync_Protected_Endpoints_Without_Credentials_When_Enabled_Should_Return_401_ProblemJson(string endpointName)
    {
        var metadata = PublicMetadataResolver.ResolveByFunctionName(endpointName);
        metadata.AllowAnonymous.Should().BeFalse();

        var middleware = CreateMiddleware(new PublicAuthOptions { Enabled = true, RequireActorOnAuthenticatedRoutes = true });
        var actorContext = new ActorContext();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/protected";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, actorContext, metadata);

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        context.Response.ContentType.Should().StartWith("application/problem+json");
        actorContext.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public async Task InvokeHttpAsync_With_OAuth2_ClaimsPrincipal_And_SubscriptionKey_Should_Prioritise_OAuth_And_Flag_Mechanic()
    {
        var middleware = CreateMiddleware(new PublicAuthOptions
        {
            Mode = PublicAuthMode.SubscriptionKeyOrOAuth2,
            ActorNameMap = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["client-app-9988"] = "Vendor Ingestion App (Mapped)"
            }
        });
        var actorContext = new ActorContext();
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/submissions/cdc_survey";
        context.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-vendor-42";
        context.Request.Headers["X-FaUAPI-Subscription-Name"] = "Vendor Surveys Ltd";
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("azp", "client-app-9988"),
            new Claim("name", "Vendor Ingestion App")
        ], authenticationType: "Bearer"));

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, actorContext);

        nextCalled.Should().BeTrue();
        actorContext.IsAuthenticated.Should().BeTrue();
        actorContext.AuthenticationType.Should().Be("FaUApiOAuth2+SubscriptionKey");
        actorContext.ActorId.Should().Be("client-app-9988");
        actorContext.ActorName.Should().Be("Vendor Ingestion App (Mapped)");
        actorContext.SubscriptionId.Should().Be("sub-vendor-42");
        actorContext.SubscriptionName.Should().Be("Vendor Surveys Ltd");
        actorContext.Metadata["authMechanic"].Should().Be("OAuth2");
        actorContext.Metadata["oauthPresent"].Should().Be("true");
        actorContext.Metadata["subscriptionPresent"].Should().Be("true");
        actorContext.Metadata["oauthClientId"].Should().Be("client-app-9988");
    }

    [Theory]
    [InlineData(PublicAuthMode.GatewaySubscriptionKey)]
    [InlineData(PublicAuthMode.SubscriptionKeyOrOAuth2)]
    public async Task InvokeHttpAsync_With_Spoofed_ClientId_Header_Alone_Should_Not_Authenticate(PublicAuthMode mode)
    {
        var middleware = CreateMiddleware(new PublicAuthOptions
        {
            Mode = mode,
            ActorNameMap = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["spoofed-client-id"] = "Victim Org"
            }
        });
        var actorContext = new ActorContext();
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.Headers["X-FaUAPI-Client-Id"] = "spoofed-client-id";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, actorContext);

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        actorContext.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public async Task InvokeHttpAsync_When_OAuth2Only_Mode_Should_Ignore_Subscription_Headers_And_Reject_401()
    {
        var middleware = CreateMiddleware(new PublicAuthOptions { Mode = PublicAuthMode.OAuth2 });
        var actorContext = new ActorContext();
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.Headers["Ocp-Apim-Subscription-Key"] = "spoofed-key";
        context.Request.Headers["X-FaUAPI-Subscription-Id"] = "sub-spoofed";
        context.Request.Headers["X-FaUAPI-Subscription-Name"] = "Spoofed Org";
        context.Request.Headers["X-FaUAPI-Client-Id"] = "spoofed-client";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, actorContext);

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        actorContext.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public async Task InvokeHttpAsync_When_OAuth2AndSubscriptionKey_Mode_Without_Both_Factors_Should_Reject_401()
    {
        var middleware = CreateMiddleware(new PublicAuthOptions { Mode = PublicAuthMode.OAuth2AndSubscriptionKey });
        var actorContext = new ActorContext();
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("azp", "client-app-only")
        ], authenticationType: "Bearer"));
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, actorContext);

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        actorContext.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public async Task InvokeHttpAsync_In_Production_Should_Ignore_QueryString_SubscriptionKey_By_Default()
    {
        var middleware = CreateMiddleware(
            new PublicAuthOptions { Mode = PublicAuthMode.GatewaySubscriptionKey },
            new TestHostEnvironment(Environments.Production));

        var actorContext = new ActorContext();
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.QueryString = new QueryString("?subscription-key=query-secret-123");
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, actorContext);

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
    }
}
