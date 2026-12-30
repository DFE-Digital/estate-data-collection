using Azure.Identity;
using Azure.Storage.Blobs;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Organisations;
using EstateDataCollection.Application.Workflow.Bookmarks;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Domain.Cde;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Infrastructure.Configuration;
using EstateDataCollection.Infrastructure.Persistence;
using EstateDataCollection.Infrastructure.Persistence.Files;
using EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;
using EstateDataCollection.Infrastructure.Workflow.Cde;
using EstateDataCollection.Infrastructure.Workflow.Pipelines;
using EstateDataCollection.Infrastructure.Workflow.ReferenceData;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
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
        typeof(NullWorkflowBookmarkStore),
        typeof(NullSubmissionFileStore),
        typeof(NullOrganisationSecurityFlagStore),
        typeof(NullOrganisationEnvelopeStore),
        typeof(NullFileValidatorCoordinator),
        typeof(NullFileInspectorCoordinator),
        typeof(NullLandingBlobStore),
        typeof(NullSasTokenGenerator),
        typeof(NullSubmissionLeaseProvider),
        typeof(NullSubmissionReadIndex),
        typeof(NullWorkflowOutboxStore),
        typeof(NullIdempotencyStore)
    ];

    /// <summary>
    /// Public-only Landing Storage options, validators, and implementations excluded from shared
    /// <see cref="AddInfrastructure"/> scanning so <c>AzureFunctions.Admin</c> remains strictly isolated
    /// from Landing Storage configuration, DI registrations, and credentials.
    /// </summary>
    private static readonly HashSet<Type> PublicOnlyOptionAndValidatorTypes =
    [
        typeof(LandingBlobStorageOptions),
        typeof(LandingBlobStorageOptionsValidator)
    ];

    private static readonly HashSet<Type> ExplicitlyRegisteredFileProviderTypes =
    [
        typeof(BlobSubmissionFileStore),
        typeof(BlobOrganisationSecurityFlagStore),
        typeof(BlobLandingBlobStore),
        typeof(EntraUserDelegationSasGenerator),
        typeof(AzuriteSharedKeySasGenerator)
    ];

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var localAssembly = typeof(DependencyInjection).Assembly;
        var appAssembly = typeof(Application.DependencyInjection).Assembly;
        
        services.TryAddScoped<ActorContext>();
        services.TryAddScoped<IActorContext>(sp => sp.GetRequiredService<ActorContext>());
        services.TryAddScoped<UserContext>();
        services.TryAddScoped<IUserContext>(sp => sp.GetRequiredService<UserContext>());


        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IStorageContainerEnsurer, StorageContainerEnsurer>();
        services.AddMemoryCache(opts => opts.SizeLimit = 2_048);
        services.AddAzureBlobStorage(configuration);

        services
            .AddConfigOptions(PublicOnlyOptionAndValidatorTypes, localAssembly, appAssembly)
            .AddCdeViewProvider(configuration)
            .AddCoreFileStorageProvider(configuration)
            .Scan(scan => scan
                .FromAssemblies(localAssembly)
                .AddClasses(classes => classes.AssignableToAny(
                    typeof(ISchemaValidator),
                    typeof(IQualityRuleEngine),
                    typeof(IRuleContextEnricher),
                    typeof(IOdcsContractParser),
                    typeof(IBusinessLogicValidator),
                    typeof(IFileValidator),
                    typeof(IFileValidatorCoordinator),
                    typeof(IFileInspector),
                    typeof(IFileInspectorCoordinator)))
                .AsImplementedInterfaces()
                .WithSingletonLifetime()
                .AddClasses(classes => classes.AssignableTo<IWorkflowStep>())
                .AsImplementedInterfaces()
                .WithScopedLifetime()
                .AddClasses(classes => classes
                    .AssignableTo<IInfrastructure>()
                    .Where(t =>
                        !NullFallbackProviderTypes.Contains(t) &&
                        !ExplicitlyRegisteredFileProviderTypes.Contains(t) &&
                        !typeof(ISchemaValidator).IsAssignableFrom(t) &&
                        !typeof(IQualityRuleEngine).IsAssignableFrom(t) &&
                        !typeof(IRuleContextEnricher).IsAssignableFrom(t) &&
                        !typeof(IOdcsContractParser).IsAssignableFrom(t) &&
                        !typeof(IBusinessLogicValidator).IsAssignableFrom(t) &&
                        !typeof(IFileValidator).IsAssignableFrom(t) &&
                        !typeof(IFileValidatorCoordinator).IsAssignableFrom(t) &&
                        !typeof(IFileInspector).IsAssignableFrom(t) &&
                        !typeof(IFileInspectorCoordinator).IsAssignableFrom(t) &&
                        !typeof(IWorkflowStep).IsAssignableFrom(t) &&
                        !typeof(ICdeViewProvider).IsAssignableFrom(t) &&
                        !typeof(ICdeViewConnector).IsAssignableFrom(t)))
                .AsImplementedInterfaces()
                .WithScopedLifetime()
                .AddClasses(classes => classes.AssignableTo<IInstrumentation>())
                .AsSelf()
                .WithSingletonLifetime())
            .AddNullWorkflowProviders();

        return services;
    }

    /// <summary>
    /// Registers Core Storage <see cref="ISubmissionFileStore"/> when <c>Files:Provider</c> is
    /// <see cref="FileStorageProviderKind.AzureBlob"/>, falling back to <see cref="NullSubmissionFileStore"/>.
    /// Safe for both Public and Admin hosts (Admin reads Core envelopes only; zero Landing Storage access).
    /// </summary>
    public static IServiceCollection AddCoreFileStorageProvider(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var fileOptions = configuration.GetSection(FileManagementOptions.SectionName).Get<FileManagementOptions>()
                          ?? new FileManagementOptions();

        if (fileOptions.Provider == FileStorageProviderKind.AzureBlob)
        {
            services.AddScoped<ISubmissionFileStore, BlobSubmissionFileStore>();
            services.AddScoped<IOrganisationSecurityFlagStore, BlobOrganisationSecurityFlagStore>();
            return services;
        }

        services.AddSingleton<ISubmissionFileStore>(NullSubmissionFileStore.Instance);
        services.AddSingleton<IOrganisationSecurityFlagStore>(NullOrganisationSecurityFlagStore.Instance);
        return services;
    }

    /// <summary>
    /// Registers Public-only Landing Storage configuration (<c>Blob:Landing</c>), runtime options validation,
    /// keyed <c>"Landing"</c> <see cref="BlobServiceClient"/>, <see cref="ILandingBlobStore"/>, and
    /// <see cref="ISasTokenGenerator"/> (Entra User Delegation SAS in hosted environments; dev-only Azurite Shared Key SAS locally).
    /// Must ONLY be called from <c>EstateDataCollection.AzureFunctions.Public</c>.
    /// </summary>
    public static IServiceCollection AddPublicFileStorage(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddRuntimeValidatedOption<LandingBlobStorageOptions, LandingBlobStorageOptionsValidator>();
        services.TryAddSingleton<LandingBlobServiceClientProvider>();

        services.AddKeyedSingleton<BlobServiceClient>(
            LandingBlobStorageOptions.KeyedClientName,
            (sp, _) =>
            {
                var provider = sp.GetRequiredService<LandingBlobServiceClientProvider>();
                var result = provider.GetClient();
                if (result.IsFailure)
                {
                    throw new InvalidOperationException(result.Error.Description);
                }

                return result.Value.Client;
            });

        var fileOptions = configuration.GetSection(FileManagementOptions.SectionName).Get<FileManagementOptions>()
                          ?? new FileManagementOptions();

        if (fileOptions.Provider != FileStorageProviderKind.AzureBlob)
        {
            return services;
        }

        services.Replace(ServiceDescriptor.Scoped<ILandingBlobStore, BlobLandingBlobStore>());
        services.TryAddSingleton<EntraUserDelegationSasGenerator>();
        services.TryAddSingleton<AzuriteSharedKeySasGenerator>();

        services.Replace(ServiceDescriptor.Singleton<ISasTokenGenerator>(sp =>
        {
            var env = sp.GetService<IHostEnvironment>();
            var isLocal = env is not null && (env.IsDevelopment() || env.IsEnvironment("Testing"));
            var landingOpts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<LandingBlobStorageOptions>>().Value;
            var hasEntraTarget = !string.IsNullOrWhiteSpace(
                                     LandingBlobStorageOptionsValidator.FirstNonEmpty(
                                         configuration["EDC_LANDING_STORAGE_BLOB_ENDPOINT"],
                                         landingOpts.BlobEndpoint,
                                         configuration["EDC_LANDING_STORAGE_ACCOUNT_NAME"],
                                         landingOpts.AccountName));

            return isLocal && !hasEntraTarget
                ? sp.GetRequiredService<AzuriteSharedKeySasGenerator>()
                : sp.GetRequiredService<EntraUserDelegationSasGenerator>();
        }));

        return services;
    }

    public static IServiceCollection AddCdeViewProvider(this IServiceCollection services, IConfiguration configuration)
    {
        var cdeOptions = configuration.GetSection(CdeViewOptions.SectionName).Get<CdeViewOptions>() ?? new CdeViewOptions();

        if (cdeOptions.Provider == CdeViewProviderKind.Composite || cdeOptions.ViewRoutes.Count > 0)
        {
            services.AddScoped<BlobStaticCdeViewProvider>();
            services.AddScoped<ICdeViewConnector>(sp => sp.GetRequiredService<BlobStaticCdeViewProvider>());
            services.AddScoped<ICdeViewProvider, CompositeCdeViewProvider>();
            return services;
        }

        if (cdeOptions.Provider == CdeViewProviderKind.BlobStatic)
        {
            services.AddScoped<BlobStaticCdeViewProvider>();
            services.AddScoped<ICdeViewProvider>(sp => sp.GetRequiredService<BlobStaticCdeViewProvider>());
            services.AddScoped<ICdeViewConnector>(sp => sp.GetRequiredService<BlobStaticCdeViewProvider>());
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
        services.TryAddSingleton<ISubmissionFileStore>(NullSubmissionFileStore.Instance);
        services.TryAddSingleton<IOrganisationSecurityFlagStore>(NullOrganisationSecurityFlagStore.Instance);
        services.TryAddSingleton<IOrganisationEnvelopeStore>(NullOrganisationEnvelopeStore.Instance);
        services.TryAddSingleton<IFileValidatorCoordinator>(NullFileValidatorCoordinator.Instance);
        services.TryAddSingleton<IFileInspectorCoordinator>(NullFileInspectorCoordinator.Instance);
        services.TryAddSingleton<ILandingBlobStore>(NullLandingBlobStore.Instance);
        services.TryAddSingleton<ISasTokenGenerator>(NullSasTokenGenerator.Instance);
        services.TryAddSingleton<ISubmissionLeaseProvider>(NullSubmissionLeaseProvider.Instance);
        services.TryAddSingleton<ISubmissionReadIndex>(NullSubmissionReadIndex.Instance);
        services.TryAddSingleton<IWorkflowOutboxStore>(NullWorkflowOutboxStore.Instance);
        services.TryAddSingleton<IIdempotencyStore>(NullIdempotencyStore.Instance);
        return services;
    }

    public static void AddAzureBlobStorage(this IServiceCollection services, IConfiguration configuration)
    {
        // Resolve user-assigned managed identity client ID if configured and register a single shared TokenCredential
        var clientId = configuration["AZURE_CLIENT_ID"];

        Azure.Core.TokenCredential credential = !string.IsNullOrWhiteSpace(clientId)
            ? new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = clientId })
            : new DefaultAzureCredential();

        services.TryAddSingleton(credential);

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
