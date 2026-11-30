using AwesomeAssertions;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.Common.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Admin;

public sealed class AdminAuthOptionsValidatorTests
{
    private const string ValidTenantId = "9c7d9dd3-840c-4b3f-818e-552865082e16";

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration BuildConfig(string? websiteAuthEnabled = null)
    {
        var values = new Dictionary<string, string?>();
        if (websiteAuthEnabled is not null)
        {
            values["WEBSITE_AUTH_ENABLED"] = websiteAuthEnabled;
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
    }

    private static AdminAutomationJwtOptions CreateValidAutomationJwt() => new()
    {
        Issuer = $"https://login.microsoftonline.com/{ValidTenantId}/v2.0",
        Audience = "api://edc-admin",
        OidcDiscoveryUrl = $"https://login.microsoftonline.com/{ValidTenantId}/v2.0/.well-known/openid-configuration"
    };

    [Fact]
    public void Validate_In_Development_Should_Allow_Disabled()
    {
        var validator = new AdminAuthOptionsValidator(
            new TestHostEnvironment(Environments.Development),
            BuildConfig());

        var result = validator.Validate(null, new AdminAuthOptions { Mode = AdminAuthMode.Disabled });

        result.Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Validate_In_Hosted_Environment_Should_Fail_When_Disabled_Or_Missing_Tenants_Or_EasyAuth(string envName)
    {
        var validator = new AdminAuthOptionsValidator(
            new TestHostEnvironment(envName),
            BuildConfig("False"));

        var result = validator.Validate(null, new AdminAuthOptions
        {
            Mode = AdminAuthMode.Disabled,
            AllowSyntheticEasyAuthHeaders = true
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("cannot be Disabled");
        result.FailureMessage.Should().Contain("AllowedTenantIds");
        result.FailureMessage.Should().Contain("AllowSyntheticEasyAuthHeaders");
        result.FailureMessage.Should().Contain("AutomationJwt");
    }

    [Fact]
    public void Validate_Should_Reject_Undefined_Mode_Enum_Value()
    {
        var validator = new AdminAuthOptionsValidator(
            new TestHostEnvironment(Environments.Production),
            BuildConfig("True"));

        var result = validator.Validate(null, new AdminAuthOptions
        {
            Mode = (AdminAuthMode)999,
            AllowedTenantIds = [ValidTenantId],
            AutomationJwt = CreateValidAutomationJwt()
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("not a valid AdminAuthMode value");
    }

    [Fact]
    public void Validate_In_Production_With_EasyAuth_Enabled_And_Missing_Platform_Var_Should_Fail()
    {
        var validator = new AdminAuthOptionsValidator(
            new TestHostEnvironment(Environments.Production),
            BuildConfig("False"));

        var result = validator.Validate(null, new AdminAuthOptions
        {
            Mode = AdminAuthMode.EasyAuth,
            AllowedTenantIds = [ValidTenantId],
            AutomationJwt = CreateValidAutomationJwt()
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("WEBSITE_AUTH_ENABLED");
    }

    [Fact]
    public void Validate_In_Production_Should_Reject_Bypass_Switches_And_Empty_RoleMappings()
    {
        var validator = new AdminAuthOptionsValidator(
            new TestHostEnvironment(Environments.Production),
            BuildConfig("True"));

        var result = validator.Validate(null, new AdminAuthOptions
        {
            Mode = AdminAuthMode.EasyAuth,
            AllowedTenantIds = [ValidTenantId],
            RequirePlatformEasyAuthEnvVar = false,
            EnforceUiSameOriginCsrf = false,
            RoleMappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [AdminRoleKeys.Operator] = "   ",
                [AdminRoleKeys.Automation] = ""
            },
            AutomationJwt = CreateValidAutomationJwt()
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("RequirePlatformEasyAuthEnvVar");
        result.FailureMessage.Should().Contain("EnforceUiSameOriginCsrf");
        result.FailureMessage.Should().Contain($"RoleMappings:{AdminRoleKeys.Operator}");
        result.FailureMessage.Should().Contain($"RoleMappings:{AdminRoleKeys.Automation}");
    }

    [Fact]
    public void Validate_In_Production_Should_Reject_Missing_AutomationJwt_Or_MultiTenant_Issuer()
    {
        var validator = new AdminAuthOptionsValidator(
            new TestHostEnvironment(Environments.Production),
            BuildConfig("True"));

        var missingJwt = validator.Validate(null, new AdminAuthOptions
        {
            Mode = AdminAuthMode.EasyAuth,
            AllowedTenantIds = [ValidTenantId]
        });

        missingJwt.Failed.Should().BeTrue();
        missingJwt.FailureMessage.Should().Contain("AutomationJwt");

        var multiTenantJwt = validator.Validate(null, new AdminAuthOptions
        {
            Mode = AdminAuthMode.EasyAuth,
            AllowedTenantIds = [ValidTenantId],
            AutomationJwt = new AdminAutomationJwtOptions
            {
                Issuer = "https://login.microsoftonline.com/common/v2.0",
                Audience = "api://edc-admin",
                OidcDiscoveryUrl = $"https://login.microsoftonline.com/{ValidTenantId}/v2.0/.well-known/openid-configuration",
                RequireHttpsMetadata = false
            }
        });

        multiTenantJwt.Failed.Should().BeTrue();
        multiTenantJwt.FailureMessage.Should().Contain("specific tenant");
        multiTenantJwt.FailureMessage.Should().Contain("RequireHttpsMetadata");
    }

    [Fact]
    public void Validate_Should_Reject_Conflicting_Disabled_Mode_And_Enabled_True()
    {
        var validator = new AdminAuthOptionsValidator(
            new TestHostEnvironment(Environments.Development),
            BuildConfig());

        var result = validator.Validate(null, new AdminAuthOptions
        {
            Mode = AdminAuthMode.Disabled,
            Enabled = true
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Enabled is true");
    }

    [Fact]
    public void Validate_Valid_Production_EasyAuth_Should_Succeed()
    {
        var validator = new AdminAuthOptionsValidator(
            new TestHostEnvironment(Environments.Production),
            BuildConfig("True"));

        var result = validator.Validate(null, new AdminAuthOptions
        {
            Mode = AdminAuthMode.EasyAuth,
            AllowedTenantIds = [ValidTenantId],
            AutomationJwt = CreateValidAutomationJwt()
        });

        result.Succeeded.Should().BeTrue();
    }
}
