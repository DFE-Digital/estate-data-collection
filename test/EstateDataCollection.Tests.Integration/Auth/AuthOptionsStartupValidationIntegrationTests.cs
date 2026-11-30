using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Rendering;
using EstateDataCollection.Application;
using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.AzureFunctions.Admin.Routes.Api;
using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.AzureFunctions.Public.Routes;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Web;
using EstateDataCollection.Domain;
using EstateDataCollection.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace EstateDataCollection.Tests.Integration.Auth;

public sealed class AuthOptionsStartupValidationIntegrationTests
{
    private const string ValidTenantId = "9c7d9dd3-840c-4b3f-818e-552865082e16";

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static ServiceProvider BuildHostServiceProvider(
        Type endpointMarkerType,
        string environmentName,
        IReadOnlyDictionary<string, string?>? overrides = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["AzureWebJobsStorage"] = "UseDevelopmentStorage=true",
            ["BlobSchemaRegistry:ContainerName"] = "schemas",
            ["BlobSchemaRegistry:DraftContainerName"] = "draft-schemas",
            ["BlobSubmissionRepository:PayloadContainerName"] = "payloads",
            ["BlobSubmissionRepository:ProcessedContainerName"] = "processed"
        };

        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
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
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(environmentName));
        services.AddFunctions(endpointMarkerType.Assembly);
        services.AddApplication();
        services.AddDomain();
        services.AddInfrastructure(config);

        if (endpointMarkerType.Assembly == typeof(GetAdminSchemasEndpoint).Assembly)
        {
            services.AddScoped<RazorComponentRenderer>();
        }

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    [Fact]
    public async Task PublicHost_In_Production_Without_AuthConfig_Should_Start_Cleanly_And_Fail_Runtime_Validation()
    {
        using var provider = BuildHostServiceProvider(typeof(GetSchemasEndpoint), Environments.Production);

        var validateStartup = () => provider.GetRequiredService<IStartupValidator>().Validate();
        validateStartup.Should().NotThrow();

        foreach (var hostedService in provider.GetServices<IHostedService>())
        {
            await hostedService.StartAsync(CancellationToken.None);
            await hostedService.StopAsync(CancellationToken.None);
        }

        var auth = provider.GetRequiredService<IOptions<PublicAuthOptions>>().Value;
        var validator = provider.GetRequiredService<IRuntimeOptionsValidator<PublicAuthOptions>>();

        var isValid = validator.TryValidate(auth, out var failures);
        isValid.Should().BeFalse();
        failures.Should().Contain(f => f.Contains("Security:PublicAuth:Mode cannot be Disabled", StringComparison.Ordinal));
    }

    [Fact]
    public void PublicHost_In_Production_With_ScalarEnabled_Should_Fail_ValidateOnStart()
    {
        using var provider = BuildHostServiceProvider(
            typeof(GetSchemasEndpoint),
            Environments.Production,
            new Dictionary<string, string?>
            {
                ["Security:PublicAuth:Mode"] = nameof(PublicAuthMode.GatewaySubscriptionKey),
                ["OpenApi:Docs:EnableScalarUi"] = "true"
            });

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>()
            .WithMessage("*OpenApi:Docs:EnableScalarUi cannot be true in Production*");
    }

    [Fact]
    public void PublicHost_In_Production_With_Valid_SubscriptionKeyOrOAuth2_Should_Pass_Validation()
    {
        using var provider = BuildHostServiceProvider(
            typeof(GetSchemasEndpoint),
            Environments.Production,
            new Dictionary<string, string?>
            {
                ["Security:PublicAuth:Mode"] = nameof(PublicAuthMode.SubscriptionKeyOrOAuth2),
                ["Security:PublicAuth:Issuer"] = $"https://login.microsoftonline.com/{ValidTenantId}/v2.0",
                ["Security:PublicAuth:Audience"] = "api://edc-public",
                ["Security:PublicAuth:OidcDiscoveryUrl"] = $"https://login.microsoftonline.com/{ValidTenantId}/v2.0/.well-known/openid-configuration",
                ["OpenApi:Docs:EnableScalarUi"] = "false"
            });

        provider.GetRequiredService<IStartupValidator>().Validate();

        var auth = provider.GetRequiredService<IOptions<PublicAuthOptions>>().Value;
        var docs = provider.GetRequiredService<IOptions<OpenApiDocsOptions>>().Value;
        var validator = provider.GetRequiredService<IRuntimeOptionsValidator<PublicAuthOptions>>();

        validator.TryValidate(auth, out var failures).Should().BeTrue();
        failures.Should().BeEmpty();
        auth.Mode.Should().Be(PublicAuthMode.SubscriptionKeyOrOAuth2);
        docs.EnableScalarUi.Should().BeFalse();
    }

    [Fact]
    public async Task AdminHost_In_Production_Without_EasyAuth_And_TenantConfig_Should_Start_Cleanly_And_Fail_Runtime_Validation()
    {
        using var provider = BuildHostServiceProvider(typeof(GetAdminSchemasEndpoint), Environments.Production);

        var validateStartup = () => provider.GetRequiredService<IStartupValidator>().Validate();
        validateStartup.Should().NotThrow();

        foreach (var hostedService in provider.GetServices<IHostedService>())
        {
            await hostedService.StartAsync(CancellationToken.None);
            await hostedService.StopAsync(CancellationToken.None);
        }

        var auth = provider.GetRequiredService<IOptions<AdminAuthOptions>>().Value;
        var validator = provider.GetRequiredService<IRuntimeOptionsValidator<AdminAuthOptions>>();

        var isValid = validator.TryValidate(auth, out var failures);
        isValid.Should().BeFalse();
        failures.Should().Contain(f => f.Contains("Security:AdminAuth:Mode cannot be Disabled", StringComparison.Ordinal));
    }

    [Fact]
    public void AdminHost_In_Production_With_Valid_EasyAuth_Config_Should_Pass_Validation()
    {
        using var provider = BuildHostServiceProvider(
            typeof(GetAdminSchemasEndpoint),
            Environments.Production,
            new Dictionary<string, string?>
            {
                ["WEBSITE_AUTH_ENABLED"] = "True",
                ["Security:AdminAuth:Mode"] = nameof(AdminAuthMode.EasyAuth),
                ["Security:AdminAuth:AllowedTenantIds:0"] = ValidTenantId,
                ["Security:AdminAuth:AutomationJwt:Issuer"] = $"https://login.microsoftonline.com/{ValidTenantId}/v2.0",
                ["Security:AdminAuth:AutomationJwt:Audience"] = "api://edc-admin",
                ["Security:AdminAuth:AutomationJwt:OidcDiscoveryUrl"] = $"https://login.microsoftonline.com/{ValidTenantId}/v2.0/.well-known/openid-configuration"
            });

        provider.GetRequiredService<IStartupValidator>().Validate();

        var auth = provider.GetRequiredService<IOptions<AdminAuthOptions>>().Value;
        var validator = provider.GetRequiredService<IRuntimeOptionsValidator<AdminAuthOptions>>();

        validator.TryValidate(auth, out var failures).Should().BeTrue();
        failures.Should().BeEmpty();
        auth.Mode.Should().Be(AdminAuthMode.EasyAuth);
        auth.AllowedTenantIds.Should().Contain(ValidTenantId);
        auth.AutomationJwt.Should().NotBeNull();
        auth.AutomationJwt!.Audience.Should().Be("api://edc-admin");
    }
}
