using AwesomeAssertions;
using EstateDataCollection.AzureFunctions.Public.Options;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Public;

public sealed class PublicAuthOptionsValidatorTests
{
    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Fact]
    public void Validate_In_Development_Should_Allow_Disabled()
    {
        var validator = new PublicAuthOptionsValidator(new TestHostEnvironment(Environments.Development));

        var result = validator.Validate(null, new PublicAuthOptions { Mode = PublicAuthMode.Disabled });

        result.Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Validate_In_Hosted_Environment_Should_Fail_When_Disabled(string envName)
    {
        var validator = new PublicAuthOptionsValidator(new TestHostEnvironment(envName));

        var result = validator.Validate(null, new PublicAuthOptions { Mode = PublicAuthMode.Disabled });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("cannot be Disabled");
    }

    [Fact]
    public void Validate_When_HostEnvironment_Missing_Should_Fail_Closed_When_Disabled()
    {
        var validator = new PublicAuthOptionsValidator();

        var result = validator.Validate(null, new PublicAuthOptions { Mode = PublicAuthMode.Disabled });

        result.Failed.Should().BeTrue();
    }

    [Fact]
    public void Validate_Should_Reject_Undefined_Mode_Enum_Value()
    {
        var validator = new PublicAuthOptionsValidator(new TestHostEnvironment(Environments.Production));

        var result = validator.Validate(null, new PublicAuthOptions
        {
            Mode = (PublicAuthMode)999
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("not a valid PublicAuthMode value");
    }

    [Fact]
    public void Validate_Should_Reject_Conflicting_Disabled_Mode_And_Enabled_True()
    {
        var validator = new PublicAuthOptionsValidator(new TestHostEnvironment(Environments.Development));

        var result = validator.Validate(null, new PublicAuthOptions
        {
            Mode = PublicAuthMode.Disabled,
            Enabled = true
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Enabled is true");
    }

    [Fact]
    public void Validate_In_Production_Should_Reject_Bypass_Switches()
    {
        var validator = new PublicAuthOptionsValidator(new TestHostEnvironment(Environments.Production));

        var result = validator.Validate(null, new PublicAuthOptions
        {
            Mode = PublicAuthMode.SubscriptionKeyOrOAuth2,
            RequireActorOnAuthenticatedRoutes = false,
            AllowSubscriptionKeyQueryParam = true,
            RequireHttpsMetadata = false,
            Issuer = "https://login.microsoftonline.com/9c7d9dd3-840c-4b3f-818e-552865082e16/v2.0",
            Audience = "api://edc-public",
            OidcDiscoveryUrl = "https://login.microsoftonline.com/9c7d9dd3-840c-4b3f-818e-552865082e16/v2.0/.well-known/openid-configuration"
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("RequireActorOnAuthenticatedRoutes");
        result.FailureMessage.Should().Contain("AllowSubscriptionKeyQueryParam");
        result.FailureMessage.Should().Contain("RequireHttpsMetadata");
    }

    [Theory]
    [InlineData("https://login.microsoftonline.com/common/v2.0")]
    [InlineData("https://login.microsoftonline.com/organizations/v2.0")]
    [InlineData("https://login.microsoftonline.com/consumers/v2.0")]
    public void Validate_In_Production_Should_Reject_MultiTenant_Entra_Issuer(string multiTenantIssuer)
    {
        var validator = new PublicAuthOptionsValidator(new TestHostEnvironment(Environments.Production));

        var result = validator.Validate(null, new PublicAuthOptions
        {
            Mode = PublicAuthMode.OAuth2,
            Issuer = multiTenantIssuer,
            Audience = "api://edc-public",
            OidcDiscoveryUrl = "https://login.microsoftonline.com/9c7d9dd3-840c-4b3f-818e-552865082e16/v2.0/.well-known/openid-configuration"
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("specific tenant");
    }

    [Fact]
    public void Validate_SubscriptionKeyOrOAuth2_Without_Oidc_Settings_Should_Fail()
    {
        var validator = new PublicAuthOptionsValidator(new TestHostEnvironment(Environments.Production));

        var result = validator.Validate(null, new PublicAuthOptions
        {
            Mode = PublicAuthMode.SubscriptionKeyOrOAuth2
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Issuer");
        result.FailureMessage.Should().Contain("Audience");
        result.FailureMessage.Should().Contain("OidcDiscoveryUrl");
    }

    [Fact]
    public void Validate_OAuth2_With_Http_DiscoveryUrl_In_Production_Should_Fail()
    {
        var validator = new PublicAuthOptionsValidator(new TestHostEnvironment(Environments.Production));

        var result = validator.Validate(null, new PublicAuthOptions
        {
            Mode = PublicAuthMode.OAuth2,
            Issuer = "https://login.microsoftonline.com/tenant/v2.0",
            Audience = "api://edc-public",
            OidcDiscoveryUrl = "http://login.microsoftonline.com/tenant/v2.0/.well-known/openid-configuration",
            RequireHttpsMetadata = false
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("must use HTTPS");
    }

    [Fact]
    public void Validate_OAuth2_With_TrustGatewayIdentityHeaders_True_Should_Fail()
    {
        var validator = new PublicAuthOptionsValidator(new TestHostEnvironment(Environments.Production));

        var result = validator.Validate(null, new PublicAuthOptions
        {
            Mode = PublicAuthMode.OAuth2,
            TrustGatewayIdentityHeaders = true,
            Issuer = "https://login.microsoftonline.com/tenant/v2.0",
            Audience = "api://edc-public",
            OidcDiscoveryUrl = "https://login.microsoftonline.com/tenant/v2.0/.well-known/openid-configuration"
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("TrustGatewayIdentityHeaders");
    }

    [Fact]
    public void Validate_Valid_Production_SubscriptionKeyOrOAuth2_Should_Succeed()
    {
        var validator = new PublicAuthOptionsValidator(new TestHostEnvironment(Environments.Production));

        var result = validator.Validate(null, new PublicAuthOptions
        {
            Mode = PublicAuthMode.SubscriptionKeyOrOAuth2,
            Issuer = "https://login.microsoftonline.com/tenant/v2.0",
            Audience = "api://edc-public",
            OidcDiscoveryUrl = "https://login.microsoftonline.com/tenant/v2.0/.well-known/openid-configuration"
        });

        result.Succeeded.Should().BeTrue();
    }
}
