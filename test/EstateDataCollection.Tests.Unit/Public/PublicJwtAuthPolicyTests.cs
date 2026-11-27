using AwesomeAssertions;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.AzureFunctions.Public.Security;
using EstateDataCollection.Common.Web.Security;
using Microsoft.AspNetCore.Http;
using msOptions = Microsoft.Extensions.Options.Options;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Public;

public sealed class PublicJwtAuthPolicyTests
{
    [Theory]
    [InlineData(PublicAuthMode.Disabled, JwtRequirementMode.Disabled)]
    [InlineData(PublicAuthMode.GatewaySubscriptionKey, JwtRequirementMode.Disabled)]
    [InlineData(PublicAuthMode.SubscriptionKeyOrOAuth2, JwtRequirementMode.Optional)]
    [InlineData(PublicAuthMode.OAuth2, JwtRequirementMode.Required)]
    [InlineData(PublicAuthMode.OAuth2AndSubscriptionKey, JwtRequirementMode.Required)]
    public void Evaluate_Should_Map_PublicAuthMode_To_Expected_JwtRequirementMode(
        PublicAuthMode publicMode,
        JwtRequirementMode expectedJwtMode)
    {
        var policy = new PublicJwtAuthPolicy(msOptions.Create(new PublicAuthOptions
        {
            Mode = publicMode,
            Issuer = "https://login.microsoftonline.com/tenant/v2.0",
            Audience = "api://edc-public",
            OidcDiscoveryUrl = "https://login.microsoftonline.com/tenant/v2.0/.well-known/openid-configuration",
            RequiredScopes = ["edc.submit"],
            RequiredRoles = ["Edc.Public.Consume"],
            ClockSkewSeconds = 45,
            RequireHttpsMetadata = true
        }));

        var decision = policy.Evaluate(new DefaultHttpContext(), EndpointAuthMetadata.DefaultProtected);

        decision.Mode.Should().Be(expectedJwtMode);
        if (expectedJwtMode != JwtRequirementMode.Disabled)
        {
            decision.ValidationOptions.Issuer.Should().Be("https://login.microsoftonline.com/tenant/v2.0");
            decision.ValidationOptions.Audience.Should().Be("api://edc-public");
            decision.ValidationOptions.RequiredScopes.Should().Equal("edc.submit");
            decision.ValidationOptions.RequiredRoles.Should().Equal("Edc.Public.Consume");
            decision.ValidationOptions.ClockSkewSeconds.Should().Be(45);
            decision.ValidationOptions.RequireHttpsMetadata.Should().BeTrue();
        }
    }
}
