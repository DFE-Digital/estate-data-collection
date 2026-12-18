using Azure.Core;
using Azure.Identity;
using Azure.Storage.Blobs;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using static System.StringComparison;

namespace EstateDataCollection.Infrastructure.Persistence.Files;

/// <summary>
/// Resolves and caches the Public-only Landing <see cref="BlobServiceClient"/> after enforcing
/// <see cref="IRuntimeOptionsValidator{LandingBlobStorageOptions}"/>. Never crashes host startup
/// when Landing Storage settings are absent; fails closed with HTTP 503 at runtime instead.
/// </summary>
public sealed class LandingBlobServiceClientProvider(
    IConfiguration configuration,
    IOptions<LandingBlobStorageOptions> options,
    IRuntimeOptionsValidator<LandingBlobStorageOptions> validator,
    IHostEnvironment? hostEnvironment = null
)
{
    private const BlobClientOptions.ServiceVersion AzuriteMaxSupportedServiceVersion =
        BlobClientOptions.ServiceVersion.V2025_11_05;

    private readonly Lock _lock = new();
    private BlobServiceClient? _cachedClient;
    private bool _usesSharedKey;
    private TokenCredential? _credential;

    public bool IsLocalEnvironment =>
        hostEnvironment is not null &&
        (hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Testing"));

    public TokenCredential? Credential => _credential;

    public Result<(BlobServiceClient Client, bool UsesSharedKey)> GetClient()
    {
        var currentOptions = options.Value;
        if (!validator.TryValidate(currentOptions, out var failures))
        {
            return Error.ServiceUnavailable(
                ErrorCodes.FileStorageNotConfigured,
                new { Message = string.Join("; ", failures) });
        }

        if (_cachedClient is not null)
        {
            return (_cachedClient, _usesSharedKey);
        }

        lock (_lock)
        {
            if (_cachedClient is not null)
            {
                return (_cachedClient, _usesSharedKey);
            }

            var created = CreateClient(configuration, currentOptions, IsLocalEnvironment);
            if (created.IsFailure)
            {
                return created.Error;
            }

            (_cachedClient, _usesSharedKey, _credential) = created.Value;
            return (_cachedClient, _usesSharedKey);
        }
    }

    internal static Result<(BlobServiceClient Client, bool UsesSharedKey, TokenCredential? Credential)> CreateClient(
        IConfiguration configuration,
        LandingBlobStorageOptions options,
        bool isLocal)
    {
        var endpoint = LandingBlobStorageOptionsValidator.FirstNonEmpty(
            configuration["EDC_LANDING_STORAGE_BLOB_ENDPOINT"],
            options.BlobEndpoint);
        var accountName = LandingBlobStorageOptionsValidator.FirstNonEmpty(
            configuration["EDC_LANDING_STORAGE_ACCOUNT_NAME"],
            options.AccountName);
        var connectionString = LandingBlobStorageOptionsValidator.FirstNonEmpty(
            options.ConnectionString,
            configuration.GetConnectionString("LandingBlobStorage"));

        if (!string.IsNullOrWhiteSpace(endpoint))
        {
            var credential = CreateManagedIdentityCredential(configuration);
            return (new BlobServiceClient(new Uri(endpoint), credential), false, credential);
        }

        if (!string.IsNullOrWhiteSpace(accountName))
        {
            var credential = CreateManagedIdentityCredential(configuration);
            return (new BlobServiceClient(new Uri($"https://{accountName}.blob.core.windows.net"), credential), false, credential);
        }

        if (!isLocal)
        {
            return Error.ServiceUnavailable(
                ErrorCodes.FileStorageNotConfigured,
                new { Message = FileMessages.FileStorageNotConfiguredReason });
        }

        var localConnection = connectionString
                              ?? configuration.GetConnectionString("BlobStorage")
                              ?? configuration["AzureWebJobsStorage"]
                              ?? configuration["Values:AzureWebJobsStorage"]
                              ?? "UseDevelopmentStorage=true";

        var client = IsAzuriteConnectionString(localConnection)
            ? new BlobServiceClient(localConnection, new BlobClientOptions(AzuriteMaxSupportedServiceVersion))
            : new BlobServiceClient(localConnection);

        return (client, true, null);
    }

    private static DefaultAzureCredential CreateManagedIdentityCredential(IConfiguration configuration)
    {
        var clientId = configuration["AZURE_CLIENT_ID"];
        return !string.IsNullOrWhiteSpace(clientId)
            ? new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = clientId })
            : new DefaultAzureCredential();
    }

    internal static bool IsAzuriteConnectionString(string connectionString)
    {
        return connectionString.Contains("UseDevelopmentStorage=true", OrdinalIgnoreCase) ||
               connectionString.Contains("AccountName=devstoreaccount1", OrdinalIgnoreCase) ||
               connectionString.Contains("127.0.0.1:10000", OrdinalIgnoreCase) ||
               connectionString.Contains("localhost:10000", OrdinalIgnoreCase);
    }
}
