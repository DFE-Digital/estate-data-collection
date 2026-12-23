using System.Reflection;
using AwesomeAssertions;
using EstateDataCollection.Application;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Guards;
using EstateDataCollection.Application.Security.Policies;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Submissions.CreateSubmission;
using EstateDataCollection.AzureFunctions.Public.Routes;
using EstateDataCollection.AzureFunctions.Public.Security;
using EstateDataCollection.AzureFunctions.Public.Security.Identity;
using EstateDataCollection.Common.Web.Endpoints;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Domain;
using EstateDataCollection.Infrastructure;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Security;

/// <summary>
/// Structural governance tests guaranteeing that no Public submission/file/schema-creation
/// endpoint can be introduced without implementing its automated security guard contract,
/// and that all registered actor policies, security guards, and identity providers have
/// unique priorities/names and valid DI lifetimes.
/// </summary>
public sealed class PublicSecurityArchitectureTests
{
    private sealed class DummyHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Fact]
    public void Every_Protected_Public_Submission_And_Create_Endpoint_Request_Should_Implement_A_Security_Guard_Contract()
    {
        var publicAssembly = typeof(PostCreateSubmissionEndpoint).Assembly;
        var metadataResolver = new FunctionAuthMetadataResolver(publicAssembly);

        var endpointTypes = publicAssembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IFunctionEndpoint).IsAssignableFrom(t))
            .ToList();

        endpointTypes.Should().NotBeEmpty();

        foreach (var endpointType in endpointTypes)
        {
            var functionMethod = endpointType
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .FirstOrDefault(m => m.GetCustomAttribute<FunctionAttribute>() is not null);
            if (functionMethod is null)
            {
                continue;
            }

            var functionName = functionMethod.GetCustomAttribute<FunctionAttribute>()!.Name;
            var metadata = metadataResolver.ResolveByFunctionName(functionName);
            if (metadata.AllowAnonymous)
            {
                continue;
            }

            var useCaseRequestTypes = endpointType
                .GetConstructors()
                .SelectMany(c => c.GetParameters())
                .Select(p => p.ParameterType)
                .Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IUseCase<,>))
                .Select(t => t.GetGenericArguments()[1])
                .ToList();

            foreach (var requestType in useCaseRequestTypes)
            {
                var hasSubmissionId = requestType.GetProperty("SubmissionId", BindingFlags.Public | BindingFlags.Instance) is not null;
                if (hasSubmissionId || requestType == typeof(CreateSubmissionRequest))
                {
                    typeof(IGuardedRequest).IsAssignableFrom(requestType).Should().BeTrue(
                        $"{endpointType.Name} dispatches {requestType.Name} which MUST implement {nameof(IGuardedRequest)}.");
                }
            }
        }
    }

    [Fact]
    public void Registered_ActorPolicies_SecurityGuards_And_IdentityProviders_Should_Build_Cleanly_With_Unique_Priorities()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AzureWebJobsStorage"] = "UseDevelopmentStorage=true",
                ["Blob:Schema:ContainerName"] = "schemas",
                ["Blob:Schema:DraftContainerName"] = "draft-schemas",
                ["Blob:Submission:PayloadContainerName"] = "payloads",
                ["Blob:Submission:ProcessedContainerName"] = "processed",
                ["CdeView:Provider"] = "Composite",
                ["CdeView:DefaultConnector"] = "blob-static"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<IHostEnvironment>(new DummyHostEnvironment());
        services.AddPublicActorIdentityProviders();
        services.AddApplication();
        services.AddDomain();
        services.AddInfrastructure(config);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
        using var scope = provider.CreateScope();

        var policies = scope.ServiceProvider.GetServices<IActorPolicy>().ToList();
        policies.Should().Contain(p => p is SurveyorActorPolicy);
        policies.Should().NotContain(p => p is NullActorPolicy);
        policies.Select(p => p.Priority).Should().OnlyHaveUniqueItems();
        policies.Select(p => p.PolicyName).Should().OnlyHaveUniqueItems();

        var guards = scope.ServiceProvider.GetServices<ISecurityGuard>().ToList();
        guards.Should().HaveCountGreaterThanOrEqualTo(4);
        guards.Select(g => g.Priority).Should().OnlyHaveUniqueItems();

        var identityProviders = scope.ServiceProvider.GetServices<IActorIdentityProvider>().ToList();
        identityProviders.Should().Contain(p => p is OAuth2ActorIdentityProvider);
        identityProviders.Should().Contain(p => p is FaUApiSubscriptionKeyIdentityProvider);
        identityProviders.Select(p => p.Priority).Should().OnlyHaveUniqueItems();
        identityProviders.Select(p => p.ProviderName).Should().OnlyHaveUniqueItems();

        scope.ServiceProvider.GetRequiredService<IActorPolicyResolver>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IActorIdentityResolver>().Should().NotBeNull();
    }
}
