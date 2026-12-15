using Azure.Identity;
using Azure.Storage.Blobs;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Workflow.Bookmarks;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Domain.Cde;
using EstateDataCollection.Infrastructure.Configuration;
using EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;
using EstateDataCollection.Infrastructure.Workflow.Cde;
using EstateDataCollection.Infrastructure.Workflow.Pipelines;
using EstateDataCollection.Infrastructure.Workflow.ReferenceData;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static System.StringComparison;

namespace EstateDataCollection.Infrastructure;

public static class DependencyInjection
{
    private const BlobClientOptions.ServiceVersion AzuriteMaxSupportedServiceVersion =
        BlobClientOptions.ServiceVersion.V2025_11_05;

    private static readonly HashSet<Type> NullFallbackProviderTypes =
    [
        typeof(NullCdeViewProvider),
        typeof(NullIdentifierIndexRepository),
        typeof(NullReferenceDataProvider),
        typeof(NullPipelineQueue),
        typeof(NullWorkflowBookmarkStore)
    ];

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var localAssembly = typeof(DependencyInjection).Assembly;
        var appAssembly = typeof(Application.DependencyInjection).Assembly;
        
        services.TryAddScoped<ActorContext>();
        services.TryAddScoped<IActorContext>(sp => sp.GetRequiredService<ActorContext>());
        services.TryAddScoped<UserContext>();
        services.TryAddScoped<IUserContext>(sp => sp.GetRequiredService<UserContext>());


        services.AddMemoryCache();
        services.AddAzureBlobStorage(configuration);

        services
            .AddConfigOptions(localAssembly, appAssembly)
            .AddCdeViewProvider(configuration)
            .Scan(scan => scan
                .FromAssemblies(localAssembly)
                .AddClasses(classes => classes.AssignableToAny(
                    typeof(ISchemaValidator),
                    typeof(IQualityRuleEngine),
                    typeof(IRuleContextEnricher),
                    typeof(IOdcsContractParser),
                    typeof(IBusinessLogicValidator)))
                .AsImplementedInterfaces()
                .WithSingletonLifetime()
                .AddClasses(classes => classes.AssignableTo<IWorkflowStep>())
                .AsImplementedInterfaces()
                .WithScopedLifetime()
                .AddClasses(classes => classes
                    .AssignableTo<IInfrastructure>()
                    .Where(t =>
                        !NullFallbackProviderTypes.Contains(t) &&
                        !typeof(ISchemaValidator).IsAssignableFrom(t) &&
                        !typeof(IQualityRuleEngine).IsAssignableFrom(t) &&
                        !typeof(IRuleContextEnricher).IsAssignableFrom(t) &&
                        !typeof(IOdcsContractParser).IsAssignableFrom(t) &&
                        !typeof(IBusinessLogicValidator).IsAssignableFrom(t) &&
                        !typeof(IWorkflowStep).IsAssignableFrom(t) &&
                        !typeof(ICdeViewProvider).IsAssignableFrom(t)))
                .AsImplementedInterfaces()
                .WithScopedLifetime()
                .AddClasses(classes => classes.AssignableTo<IInstrumentation>())
                .AsSelf()
                .WithTransientLifetime())
            .AddNullWorkflowProviders();

        return services;
    }

    public static IServiceCollection AddCdeViewProvider(this IServiceCollection services, IConfiguration configuration)
    {
        var cdeOptions = configuration.GetSection(CdeViewOptions.SectionName).Get<CdeViewOptions>() ?? new CdeViewOptions();

        if (cdeOptions.Provider == CdeViewProviderKind.BlobStatic)
        {
            services.AddScoped<ICdeViewProvider, BlobStaticCdeViewProvider>();
            return services;
        }
        
        // Fallback
        services.AddSingleton<ICdeViewProvider>(NullCdeViewProvider.Instance);
        return services;
    }

    /// <summary>
    /// Registers pure Null Object fallbacks for optional workflow providers only when no concrete
    /// implementation has already been registered in DI (ADR 0030).
    /// </summary>
    public static IServiceCollection AddNullWorkflowProviders(this IServiceCollection services)
    {
        services.TryAddSingleton<ICdeViewProvider>(NullCdeViewProvider.Instance);
        services.TryAddSingleton<IIdentifierIndexRepository>(NullIdentifierIndexRepository.Instance);
        services.TryAddSingleton<IReferenceDataProvider>(NullReferenceDataProvider.Instance);
        services.TryAddSingleton<IPipelineQueue>(NullPipelineQueue.Instance);
        services.TryAddSingleton<IWorkflowBookmarkStore>(NullWorkflowBookmarkStore.Instance);
        return services;
    }

    public static void AddAzureBlobStorage(this IServiceCollection services, IConfiguration configuration)
    {
        // Resolve user-assigned managed identity client ID if configured
        var clientId = configuration["AZURE_CLIENT_ID"];

        var credential = !string.IsNullOrWhiteSpace(clientId)
            ? new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = clientId })
            : new DefaultAzureCredential();

        // Check for Entra ID / Managed Identity application blob storage endpoint
        var blobEndpoint = configuration["EDC_STORAGE_BLOB_ENDPOINT"];

        var accountName = configuration["EDC_STORAGE_ACCOUNT_NAME"];

        // Check for explicit connection string (not AzureWebJobsStorage)
        var blobConnectionString = configuration.GetConnectionString("BlobStorage");

        if (!string.IsNullOrWhiteSpace(blobEndpoint))
        {
            // Entra ID with User-Assigned Managed Identity via Endpoint URI
            services.AddSingleton(new BlobServiceClient(new Uri(blobEndpoint), credential));
        }
        else if (!string.IsNullOrWhiteSpace(accountName))
        {
            // Entra ID with User-Assigned Managed Identity via Account Name
            services.AddSingleton(new BlobServiceClient(new Uri($"https://{accountName}.blob.core.windows.net"),
                credential));
        }
        else if (!string.IsNullOrWhiteSpace(blobConnectionString))
        {
            // Explicit connection string
            services.AddSingleton(CreateBlobServiceClient(blobConnectionString));
        }
        else
        {
            // Local development fallback (Azurite)
            var azuriteStorage = configuration["AzureWebJobsStorage"]
                                 ?? configuration["Values:AzureWebJobsStorage"]
                                 ?? "UseDevelopmentStorage=true";

            if (azuriteStorage.StartsWith("DefaultEndpointsProtocol=", OrdinalIgnoreCase) ||
                azuriteStorage.StartsWith("UseDevelopmentStorage=", OrdinalIgnoreCase))
            {
                services.AddSingleton(CreateBlobServiceClient(azuriteStorage));
            }
            else
            {
                services.AddSingleton(CreateBlobServiceClient("UseDevelopmentStorage=true"));
            }
        }
    }

    private static BlobServiceClient CreateBlobServiceClient(string connectionString)
    {
        if (IsAzuriteConnectionString(connectionString))
        {
            return new BlobServiceClient(connectionString, new BlobClientOptions(AzuriteMaxSupportedServiceVersion));
        }

        return new BlobServiceClient(connectionString);
    }

    private static bool IsAzuriteConnectionString(string connectionString)
    {
        return connectionString.Contains("UseDevelopmentStorage=true", OrdinalIgnoreCase) ||
               connectionString.Contains("AccountName=devstoreaccount1", OrdinalIgnoreCase) ||
               connectionString.Contains("127.0.0.1:10000", OrdinalIgnoreCase) ||
               connectionString.Contains("localhost:10000", OrdinalIgnoreCase);
    }
}
