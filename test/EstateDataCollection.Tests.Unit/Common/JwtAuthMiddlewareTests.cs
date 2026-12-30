using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using AwesomeAssertions;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Web.Middleware;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Common.Web.Security.Interfaces;
using EstateDataCollection.Tests.Common.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Common;

public sealed class JwtAuthMiddlewareTests
{
    private const string DefaultAudience = "api://edc-public";

    private sealed class StubPolicy(JwtAuthPolicyDecision decision) : IJwtAuthPolicy
    {
        public JwtAuthPolicyDecision Evaluate(HttpContext httpContext, EndpointAuthMetadata metadata) => decision;
    }

    [RequireScopes("edc.write", "edc.admin")]
    [RequireRoles("Edc.Public.Consume")]
    private sealed class SampleScopedEndpoint
    {
        [Function("SampleScoped")]
        [RequireScopes("edc.sessions")]
        public void Run() { }
    }

    private static JwtValidationOptions CreateOptions(
        TestOidcIdentityProvider idp,
        string[]? requiredScopes = null,
        string[]? requiredRoles = null,
        string[]? allowedTenants = null)
    {
        return new JwtValidationOptions
        {
            Issuer = idp.Issuer,
            Audience = DefaultAudience,
            OidcDiscoveryUrl = idp.DiscoveryUrl,
            RequiredScopes = requiredScopes ?? [],
            RequiredRoles = requiredRoles ?? [],
            AllowedTenantIds = allowedTenants ?? [],
            RequireHttpsMetadata = true
        };
    }

    private static JwtAuthMiddleware CreateMiddleware(
        IOidcConfigurationManagerProvider configProvider,
        JwtAuthPolicyDecision decision)
    {
        return new JwtAuthMiddleware(
            configProvider,
            NullLogger<JwtAuthMiddleware>.Instance,
            new StubPolicy(decision));
    }

    [Fact]
    public async Task InvokeHttpAsync_With_Valid_M2M_Roles_Jwt_And_No_Scp_Should_Pass_When_Scopes_Are_Unset()
    {
        using var idp = new TestOidcIdentityProvider();
        using var configProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var middleware = CreateMiddleware(
            configProvider,
            new JwtAuthPolicyDecision(
                JwtRequirementMode.Required,
                CreateOptions(idp, requiredRoles: ["Edc.Public.Consume"])));

        var token = idp.IssueToken(claims:
        [
            new Claim("azp", "client-m2m-01"),
            new Claim("name", "Pilot M2M Client"),
            new Claim("roles", "Edc.Public.Consume")
        ]);

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.Headers.Authorization = $"Bearer {token}";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeTrue();
        context.User.Identity?.IsAuthenticated.Should().BeTrue();
        context.User.FindFirst("azp")?.Value.Should().Be("client-m2m-01");
        context.User.FindFirst("name")?.Value.Should().Be("Pilot M2M Client");
    }

    [Fact]
    public async Task InvokeHttpAsync_With_Valid_Jwt_And_Empty_RequiredScopes_And_Roles_Should_Pass_Even_Without_Scp()
    {
        using var idp = new TestOidcIdentityProvider();
        using var configProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var middleware = CreateMiddleware(
            configProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Required, CreateOptions(idp)));

        var token = idp.IssueToken(claims:
        [
            new Claim("azp", "client-pure-m2m")
        ]);

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/submissions/cdc";
        context.Request.Headers.Authorization = $"Bearer {token}";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeTrue();
        context.User.Identity?.IsAuthenticated.Should().BeTrue();
    }

    [Fact]
    public async Task InvokeHttpAsync_With_Valid_Delegated_Scp_Jwt_Should_Enforce_RequiredScopes_And_Endpoint_Scopes()
    {
        using var idp = new TestOidcIdentityProvider();
        using var configProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var middleware = CreateMiddleware(
            configProvider,
            new JwtAuthPolicyDecision(
                JwtRequirementMode.Required,
                CreateOptions(idp, requiredScopes: ["edc.read", "edc.write"])));

        var runMethod = typeof(SampleScopedEndpoint).GetMethod(nameof(SampleScopedEndpoint.Run))!;
        var metadata = FunctionAuthMetadataResolver.ExtractMetadata("SampleScoped", typeof(SampleScopedEndpoint), runMethod);
        metadata.ScopeRequirements.Should().HaveCount(2);

        var validToken = idp.IssueToken(claims:
        [
            new Claim("azp", "delegated-client"),
            new Claim("scp", "edc.write edc.sessions")
        ]);

        var passContext = new DefaultHttpContext();
        passContext.Request.Path = "/api/submissions/cdc";
        passContext.Request.Headers.Authorization = $"Bearer {validToken}";

        var passNextCalled = false;
        await middleware.InvokeHttpAsync(passContext, () =>
        {
            passNextCalled = true;
            return Task.CompletedTask;
        }, metadata);

        passNextCalled.Should().BeTrue();

        var insufficientToken = idp.IssueToken(claims:
        [
            new Claim("azp", "delegated-client"),
            new Claim("scp", "edc.write") // missing edc.sessions required by endpoint method
        ]);

        var failContext = new DefaultHttpContext();
        failContext.Request.Path = "/api/submissions/cdc";
        failContext.Request.Headers.Authorization = $"Bearer {insufficientToken}";
        failContext.Response.Body = new MemoryStream();

        var failNextCalled = false;
        await middleware.InvokeHttpAsync(failContext, () =>
        {
            failNextCalled = true;
            return Task.CompletedTask;
        }, metadata);

        failNextCalled.Should().BeFalse();
        failContext.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        failContext.Response.Headers.WWWAuthenticate.ToString().Should().Contain("insufficient_scope");
    }

    [Fact]
    public async Task InvokeHttpAsync_With_Missing_RequiredRole_Should_Return_403_Forbidden()
    {
        using var idp = new TestOidcIdentityProvider();
        using var configProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var middleware = CreateMiddleware(
            configProvider,
            new JwtAuthPolicyDecision(
                JwtRequirementMode.Required,
                CreateOptions(idp, requiredRoles: ["Edc.Public.Consume"])));

        var token = idp.IssueToken(claims:
        [
            new Claim("azp", "wrong-role-app"),
            new Claim("roles", "Some.Other.Role")
        ]);

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.Headers.Authorization = $"Bearer {token}";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        context.Response.ContentType.Should().StartWith("application/problem+json");
    }

    [Fact]
    public async Task InvokeHttpAsync_With_Expired_WrongIssuer_WrongAudience_Or_UntrustedSignature_Should_Return_401()
    {
        using var idp = new TestOidcIdentityProvider();
        using var configProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var middleware = CreateMiddleware(
            configProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Required, CreateOptions(idp)));

        var expiredToken = idp.IssueToken(
            expires: DateTime.UtcNow.AddMinutes(-10),
            notBefore: DateTime.UtcNow.AddMinutes(-20));

        var wrongIssuerToken = idp.IssueToken(issuer: "https://evil.example.com/v2.0");
        var wrongAudienceToken = idp.IssueToken(audience: "api://other-service");

        using var untrustedKeyRsa = TestOidcIdentityProvider.CreateUntrustedSigningKey().Rsa;
        var untrustedKey = new RsaSecurityKey(untrustedKeyRsa) { KeyId = idp.ActiveKeyId };
        var badSigToken = idp.IssueToken(overrideSigningKey: untrustedKey);

        foreach (var badToken in new[] { expiredToken, wrongIssuerToken, wrongAudienceToken, badSigToken })
        {
            var context = new DefaultHttpContext();
            context.Request.Path = "/api/contracts";
            context.Request.Headers.Authorization = $"Bearer {badToken}";
            context.Response.Body = new MemoryStream();

            var nextCalled = false;
            await middleware.InvokeHttpAsync(context, () =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            });

            nextCalled.Should().BeFalse();
            context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
            context.Response.Headers.WWWAuthenticate.ToString().Should().Contain("invalid_token");
        }
    }

    [Fact]
    public async Task InvokeHttpAsync_With_InvalidSignature_For_Known_Kid_Should_Not_Trigger_Oidc_Refresh()
    {
        using var idp = new TestOidcIdentityProvider();
        using var realProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var realConfig = await realProvider.GetManager(idp.DiscoveryUrl, true).GetConfigurationAsync(CancellationToken.None);

        var mockConfigManager = Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        mockConfigManager.GetConfigurationAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(realConfig));

        var mockProvider = Substitute.For<IOidcConfigurationManagerProvider>();
        mockProvider.GetManager(idp.DiscoveryUrl, true).Returns(mockConfigManager);

        using var untrustedKeyRsa = TestOidcIdentityProvider.CreateUntrustedSigningKey().Rsa;
        var untrustedKey = new RsaSecurityKey(untrustedKeyRsa) { KeyId = idp.ActiveKeyId };
        var forgedToken = idp.IssueToken(overrideSigningKey: untrustedKey);

        var middleware = CreateMiddleware(
            mockProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Required, CreateOptions(idp)));

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.Headers.Authorization = $"Bearer {forgedToken}";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        mockConfigManager.DidNotReceive().RequestRefresh();
        await mockConfigManager.Received(1).GetConfigurationAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InvokeHttpAsync_When_Oidc_Outage_Occurs_During_KeyRotation_Refresh_Should_Return_503()
    {
        using var idp = new TestOidcIdentityProvider();
        var oldKid = idp.ActiveKeyId;
        idp.RotateKey("key-2", retainPreviousKeys: true);
        var rotatedToken = idp.IssueToken(claims: [new Claim("azp", "client-rotated")]);

        using var realProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var realConfig = await realProvider.GetManager(idp.DiscoveryUrl, true).GetConfigurationAsync(CancellationToken.None);

        var staleKeyOnlyConfig = new OpenIdConnectConfiguration { Issuer = idp.Issuer };
        foreach (var k in realConfig.SigningKeys.Where(k => k.KeyId == oldKid))
        {
            staleKeyOnlyConfig.SigningKeys.Add(k);
        }

        var mockConfigManager = Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        mockConfigManager.GetConfigurationAsync(Arg.Any<CancellationToken>())
            .Returns(
                Task.FromResult(staleKeyOnlyConfig),
                Task.FromException<OpenIdConnectConfiguration>(new HttpRequestException("OIDC endpoint unavailable")));

        var mockProvider = Substitute.For<IOidcConfigurationManagerProvider>();
        mockProvider.GetManager(idp.DiscoveryUrl, true).Returns(mockConfigManager);

        var middleware = CreateMiddleware(
            mockProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Required, CreateOptions(idp)));

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.Headers.Authorization = $"Bearer {rotatedToken}";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        context.Response.ContentType.Should().StartWith("application/problem+json");
        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        body.Should().Contain("Auth.IdentityProviderUnavailable");
    }

    [Fact]
    public async Task InvokeHttpAsync_With_Symmetric_Hmac_Token_Should_Return_401_Even_If_Key_Present()
    {
        using var idp = new TestOidcIdentityProvider();
        var symmetricKey = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes("0123456789abcdef0123456789abcdef"))
        {
            KeyId = "hmac-key-1"
        };

        var oidcConfig = new OpenIdConnectConfiguration { Issuer = idp.Issuer };
        oidcConfig.SigningKeys.Add(symmetricKey);

        var mockConfigManager = Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        mockConfigManager.GetConfigurationAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(oidcConfig));

        var mockProvider = Substitute.For<IOidcConfigurationManagerProvider>();
        mockProvider.GetManager(idp.DiscoveryUrl, true).Returns(mockConfigManager);

        var handler = new JwtSecurityTokenHandler();
        var hmacToken = handler.WriteToken(new JwtSecurityToken(
            issuer: idp.Issuer,
            audience: DefaultAudience,
            claims: [new Claim("azp", "hmac-attacker")],
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(symmetricKey, SecurityAlgorithms.HmacSha256)));

        var middleware = CreateMiddleware(
            mockProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Required, CreateOptions(idp)));

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.Headers.Authorization = $"Bearer {hmacToken}";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        context.Response.Headers.WWWAuthenticate.ToString().Should().Contain("invalid_token");
    }

    [Theory]
    [InlineData("Basic dXNlcjpwYXNz")]
    [InlineData("Bearer")]
    [InlineData("Bearer   ")]
    [InlineData("Bearer token-part-1 token-part-2")]
    public async Task InvokeHttpAsync_In_Optional_Mode_With_Malformed_AuthHeader_And_SubscriptionKey_Should_Fail_401_Without_Fallback(
        string authHeader)
    {
        using var idp = new TestOidcIdentityProvider();
        using var configProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var middleware = CreateMiddleware(
            configProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Optional, CreateOptions(idp)));

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.Headers.Authorization = authHeader;
        context.Request.Headers["Ocp-Apim-Subscription-Key"] = "valid-looking-sub-key";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        context.Response.Headers.WWWAuthenticate.ToString().Should().Contain("invalid_request");
    }

    [Fact]
    public async Task InvokeHttpAsync_In_Optional_Mode_With_Invalid_Jwt_And_Valid_SubscriptionKey_Should_Fail_401_Without_Fallback()
    {
        using var idp = new TestOidcIdentityProvider();
        using var configProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var middleware = CreateMiddleware(
            configProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Optional, CreateOptions(idp)));

        var wrongAudienceToken = idp.IssueToken(audience: "api://someone-else");

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.Headers.Authorization = $"Bearer {wrongAudienceToken}";
        context.Request.Headers["Ocp-Apim-Subscription-Key"] = "valid-looking-sub-key";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
    }

    [Fact]
    public async Task InvokeHttpAsync_In_Optional_Mode_Without_AuthorizationHeader_Should_Pass_Through()
    {
        using var idp = new TestOidcIdentityProvider();
        using var configProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var middleware = CreateMiddleware(
            configProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Optional, CreateOptions(idp)));

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.Headers["Ocp-Apim-Subscription-Key"] = "sub-key-123";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeTrue();
        context.User.Identity?.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public async Task InvokeHttpAsync_In_Required_Mode_Without_AuthorizationHeader_Should_Return_401()
    {
        using var idp = new TestOidcIdentityProvider();
        using var configProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var middleware = CreateMiddleware(
            configProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Required, CreateOptions(idp)));

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        context.Response.Headers.WWWAuthenticate.ToString().Should().Be("Bearer");
    }

    [Fact]
    public async Task InvokeHttpAsync_AllowAnonymous_Should_Skip_Jwt_Validation()
    {
        using var idp = new TestOidcIdentityProvider();
        using var configProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var middleware = CreateMiddleware(
            configProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Required, CreateOptions(idp)));

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/about";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(
            context,
            () =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            EndpointAuthMetadata.Anonymous);

        nextCalled.Should().BeTrue();
        idp.DiscoveryFetchCount.Should().Be(0);
    }

    [Fact]
    public async Task InvokeHttpAsync_AllowAnonymous_With_Valid_Bearer_Should_Populate_User_Principal()
    {
        using var idp = new TestOidcIdentityProvider();
        using var configProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var middleware = CreateMiddleware(
            configProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Required, CreateOptions(idp)));

        var token = idp.IssueToken(claims:
        [
            new Claim("azp", "about-probe-client"),
            new Claim("name", "About Probe Client")
        ]);

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/about";
        context.Request.Headers.Authorization = $"Bearer {token}";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(
            context,
            () =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            EndpointAuthMetadata.Anonymous);

        nextCalled.Should().BeTrue();
        context.User.Identity?.IsAuthenticated.Should().BeTrue();
        context.User.FindFirst("azp")?.Value.Should().Be("about-probe-client");
    }

    [Fact]
    public async Task InvokeHttpAsync_AllowAnonymous_With_Invalid_Or_Malformed_Bearer_Should_Pass_Through_Anonymously()
    {
        using var idp = new TestOidcIdentityProvider();
        using var configProvider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var middleware = CreateMiddleware(
            configProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Required, CreateOptions(idp)));

        var badAudienceToken = idp.IssueToken(audience: "api://wrong-audience");

        foreach (var header in new[] { $"Bearer {badAudienceToken}", "Basic dXNlcjpwYXNz", "Bearer not-a-jwt" })
        {
            var context = new DefaultHttpContext();
            context.Request.Path = "/api/about";
            context.Request.Headers.Authorization = header;
            context.Response.Body = new MemoryStream();

            var nextCalled = false;
            await middleware.InvokeHttpAsync(
                context,
                () =>
                {
                    nextCalled = true;
                    return Task.CompletedTask;
                },
                EndpointAuthMetadata.Anonymous);

            nextCalled.Should().BeTrue();
            context.User.Identity?.IsAuthenticated.Should().BeFalse();
        }
    }

    [Fact]
    public async Task InvokeHttpAsync_When_SigningKey_Rotates_Should_Refresh_Oidc_Config_And_Succeed()
    {
        using var idp = new TestOidcIdentityProvider();
        var oldKid = idp.ActiveKeyId;

        var firstToken = idp.IssueToken(claims: [new Claim("azp", "client-a")]);
        var firstHandler = new JwtSecurityTokenHandler();
        var parsedFirst = firstHandler.ReadJwtToken(firstToken);
        parsedFirst.Header.Kid.Should().Be(oldKid);

        // Rotate key on IDP so new tokens use key-2
        var newKid = idp.RotateKey("key-2", retainPreviousKeys: true);
        var rotatedToken = idp.IssueToken(claims: [new Claim("azp", "client-rotated")]);

        using var provider = new OidcConfigurationManagerProvider(idp.MessageHandler);
        var realConfig = await provider.GetManager(idp.DiscoveryUrl, true).GetConfigurationAsync(CancellationToken.None);

        var staleKeyOnlyConfig = new OpenIdConnectConfiguration { Issuer = idp.Issuer };
        foreach (var k in realConfig.SigningKeys.Where(k => k.KeyId == oldKid))
        {
            staleKeyOnlyConfig.SigningKeys.Add(k);
        }

        var refreshedConfig = new OpenIdConnectConfiguration { Issuer = idp.Issuer };
        foreach (var k in realConfig.SigningKeys)
        {
            refreshedConfig.SigningKeys.Add(k);
        }

        var mockConfigManager = Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        mockConfigManager.GetConfigurationAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(staleKeyOnlyConfig), Task.FromResult(refreshedConfig));

        var mockProvider = Substitute.For<IOidcConfigurationManagerProvider>();
        mockProvider.GetManager(idp.DiscoveryUrl, true).Returns(mockConfigManager);

        var middleware = CreateMiddleware(
            mockProvider,
            new JwtAuthPolicyDecision(JwtRequirementMode.Required, CreateOptions(idp)));

        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";
        context.Request.Headers.Authorization = $"Bearer {rotatedToken}";

        var nextCalled = false;
        await middleware.InvokeHttpAsync(context, () =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        newKid.Should().Be("key-2");
        nextCalled.Should().BeTrue();
        mockConfigManager.Received(1).RequestRefresh();
        await mockConfigManager.Received(2).GetConfigurationAsync(Arg.Any<CancellationToken>());
        context.User.FindFirst("azp")?.Value.Should().Be("client-rotated");
    }
}
