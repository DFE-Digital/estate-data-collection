using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Domain.Files;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence.Files;

/// <summary>
/// Runtime fail-closed validator for Public-only <see cref="LandingBlobStorageOptions"/>.
/// Logs misconfiguration once at startup via <see cref="Configuration.RuntimeOptionsValidationLogger{TOptions}"/>
/// without crashing host boot, and is checked at runtime before SAS minting or Landing Storage access
/// so Public file operations fail closed with HTTP 503.
/// </summary>
public sealed class LandingBlobStorageOptionsValidator(
    IConfiguration configuration,
    IOptions<FileManagementOptions> fileOptions,
    IHostEnvironment? hostEnvironment = null
) : IValidateOptions<LandingBlobStorageOptions>, IRuntimeOptionsValidator<LandingBlobStorageOptions>
{
    public bool TryValidate(LandingBlobStorageOptions options, out IReadOnlyList<string> failures)
    {
        var result = Validate(name: null, options);
        if (result.Failed)
        {
            failures = result.Failures?.ToArray()
                       ?? [result.FailureMessage ?? "Landing blob storage configuration is invalid."];
            return false;
        }

        failures = [];
        return true;
    }

    public ValidateOptionsResult Validate(string? name, LandingBlobStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // When file management uses the Null provider, Landing Storage is not required.
        if (fileOptions.Value.Provider != FileStorageProviderKind.AzureBlob)
        {
            return ValidateOptionsResult.Success;
        }

        var errors = new List<string>();
        var isLocal = hostEnvironment is not null &&
                      (hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Testing"));

        if (string.IsNullOrWhiteSpace(options.ContainerName))
        {
            errors.Add("Blob:Landing:ContainerName must be configured when Files:Provider is AzureBlob.");
        }

        var resolvedEndpoint = FirstNonEmpty(
            configuration["EDC_LANDING_STORAGE_BLOB_ENDPOINT"],
            options.BlobEndpoint);
        var resolvedAccountName = FirstNonEmpty(
            configuration["EDC_LANDING_STORAGE_ACCOUNT_NAME"],
            options.AccountName);
        var resolvedConnectionString = FirstNonEmpty(
            options.ConnectionString,
            configuration.GetConnectionString("LandingBlobStorage"));

        if (!isLocal)
        {
            if (!string.IsNullOrWhiteSpace(resolvedConnectionString))
            {
                errors.Add(
                    "Landing Storage shared-key connection strings are forbidden outside Development/Testing. " +
                    "Configure EDC_LANDING_STORAGE_BLOB_ENDPOINT or EDC_LANDING_STORAGE_ACCOUNT_NAME with Managed Identity.");
            }

            if (string.IsNullOrWhiteSpace(resolvedEndpoint) && string.IsNullOrWhiteSpace(resolvedAccountName))
            {
                errors.Add(
                    "EDC_LANDING_STORAGE_BLOB_ENDPOINT or EDC_LANDING_STORAGE_ACCOUNT_NAME must be configured when Files:Provider is AzureBlob.");
            }
        }

        if (!string.IsNullOrWhiteSpace(resolvedEndpoint))
        {
            if (!Uri.TryCreate(resolvedEndpoint, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                errors.Add("EDC_LANDING_STORAGE_BLOB_ENDPOINT must be a valid absolute HTTP/HTTPS URI.");
            }
            else if (!isLocal && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("EDC_LANDING_STORAGE_BLOB_ENDPOINT must use HTTPS in non-Development/Testing environments.");
            }
        }

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }

    internal static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate.Trim();
            }
        }

        return null;
    }
}
