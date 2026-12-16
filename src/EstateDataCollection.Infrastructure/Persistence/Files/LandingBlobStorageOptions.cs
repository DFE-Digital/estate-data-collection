using EstateDataCollection.Common.Markers;

namespace EstateDataCollection.Infrastructure.Persistence.Files;

/// <summary>
/// Public-only Landing Storage Account configuration (<c>Blob:Landing</c>, ADR 0023, ADR 0033).
/// Registered exclusively on <c>EstateDataCollection.AzureFunctions.Public</c> with
/// <see cref="ValidateOnStart"/> set to <c>false</c> and validated via
/// <see cref="IRuntimeOptionsValidator{TOptions}"/> so host startup &amp; trigger sync never crash while
/// Public file operations fail closed with HTTP 503 when misconfigured.
/// Never registered on <c>EstateDataCollection.AzureFunctions.Admin</c>.
/// </summary>
public sealed class LandingBlobStorageOptions : IOption<LandingBlobStorageOptions>
{
    public const string KeyedClientName = "Landing";

    public static string SectionName => "Blob:Landing";

    public static bool ValidateOnStart => false;

    /// <summary>
    /// Optional explicit Landing Storage Blob endpoint URI. Usually provided via
    /// <c>EDC_LANDING_STORAGE_BLOB_ENDPOINT</c> environment variable.
    /// </summary>
    public string? BlobEndpoint { get; init; }

    /// <summary>
    /// Optional explicit Landing Storage Account name. Usually provided via
    /// <c>EDC_LANDING_STORAGE_ACCOUNT_NAME</c> environment variable.
    /// </summary>
    public string? AccountName { get; init; }

    /// <summary>
    /// Local Development/Testing connection string override (for example, Azurite).
    /// Rejected in all non-Development/Testing environments because Shared Key access is disabled on Landing Storage.
    /// </summary>
    public string? ConnectionString { get; init; }

    /// <summary>
    /// Ephemeral direct-upload dropzone container name. Defaults to <c>landing</c>.
    /// </summary>
    public string ContainerName { get; init; } = "landing";

    /// <summary>
    /// Optional forensic quarantine container name. When blank or omitted, quarantine copying is disabled
    /// and malicious uploads are simply deleted from <see cref="ContainerName"/>.
    /// </summary>
    public string QuarantineContainerName { get; init; } = string.Empty;

    /// <summary>
    /// Optional Event Grid topic resource ID verified by triage triggers in hosted environments.
    /// </summary>
    public string ExpectedEventGridTopic { get; init; } = string.Empty;

    public bool IsQuarantineConfigured => !string.IsNullOrWhiteSpace(QuarantineContainerName);
}
