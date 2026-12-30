using AwesomeAssertions;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.AzureFunctions.Admin.Security;
using EstateDataCollection.Common.Web.Security;
using Microsoft.AspNetCore.Http;
using Xunit;
using msOptions = Microsoft.Extensions.Options.Options;

namespace EstateDataCollection.Tests.Unit.Admin;

public sealed class AdminJwtAuthPolicyTests
{
    private static AdminAuthOptions CreateEnabledOptions() => new()
    {
        Mode = AdminAuthMode.EasyAuth,
        AllowedTenantIds = ["9c7d9dd3-840c-4b3f-818e-552865082e16"],
        AutomationJwt = new AdminAutomationJwtOptions
        {
            Issuer = "https://login.microsoftonline.com/9c7d9dd3-840c-4b3f-818e-552865082e16/v2.0",
            Audience = "api://edc-admin",
            OidcDiscoveryUrl = "https://login.microsoftonline.com/9c7d9dd3-840c-4b3f-818e-552865082e16/v2.0/.well-known/openid-configuration"
        }
    };

    [Theory]
    [InlineData("/api")]
    [InlineData("/api/contracts")]
    [InlineData("/api/contracts/verify")]
    [InlineData("/API/schemas/tests/run")]
    public void Evaluate_When_Enabled_On_Api_Path_Should_Require_Jwt_And_Defer_Endpoint_Role_Mapping(string path)
    {
        var policy = new AdminJwtAuthPolicy(msOptions.Create(CreateEnabledOptions()));
        var context = new DefaultHttpContext();
        context.Request.Path = path;

        var decision = policy.Evaluate(context, EndpointAuthMetadata.DefaultProtected);

        decision.Mode.Should().Be(JwtRequirementMode.Required);
        decision.EnforceEndpointRoleAttributes.Should().BeFalse();
        decision.ValidationOptions.Audience.Should().Be("api://edc-admin");
        decision.ValidationOptions.AllowedTenantIds.Should().Contain("9c7d9dd3-840c-4b3f-818e-552865082e16");
    }

    [Theory]
    [InlineData("/manage")]
    [InlineData("/manage/contracts")]
    [InlineData("/assets/css/dfe-branding.css")]
    [InlineData("/apiv2/other")]
    public void Evaluate_When_Enabled_On_Non_Api_Path_Should_Skip_Even_With_Json_Accept_Header(string path)
    {
        var policy = new AdminJwtAuthPolicy(msOptions.Create(CreateEnabledOptions()));
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.Headers.Accept = "application/json";

        var decision = policy.Evaluate(context, EndpointAuthMetadata.DefaultProtected);

        decision.Mode.Should().Be(JwtRequirementMode.Disabled);
    }

    [Fact]
    public void Evaluate_When_Disabled_Should_Skip_Api_Routes()
    {
        var policy = new AdminJwtAuthPolicy(msOptions.Create(new AdminAuthOptions
        {
            Mode = AdminAuthMode.Disabled
        }));
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/contracts";

        var decision = policy.Evaluate(context, EndpointAuthMetadata.DefaultProtected);

        decision.Mode.Should().Be(JwtRequirementMode.Disabled);
    }
}
