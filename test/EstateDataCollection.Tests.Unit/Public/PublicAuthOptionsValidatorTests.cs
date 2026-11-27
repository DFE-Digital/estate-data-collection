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
