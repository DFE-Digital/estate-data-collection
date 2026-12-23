using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Infrastructure.Persistence.Files;

public sealed partial class BlobLandingBlobStoreInstrumentation(
    ILogger<BlobLandingBlobStore> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Deleted landing blob {BlobName} from container {ContainerName} (existed={Existed})"
    )]
    public partial void LandingBlobDeleted(string containerName, string blobName, bool existed);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to delete landing blob {BlobName} from container {ContainerName}: {Error}"
    )]
    public partial void LandingBlobDeleteFailed(string containerName, string blobName, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to check existence of landing blob {BlobName} in container {ContainerName}: {Error}"
    )]
    public partial void LandingBlobExistsFailed(string containerName, string blobName, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "SECURITY ALERT: Landing blob {BlobName} failed ETag precondition check (expected={ExpectedETag}); possible TOCTOU overwrite."
    )]
    public partial void LandingBlobETagMismatch(string blobName, string? expectedETag);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to open landing blob {BlobName} in container {ContainerName}: {Error}"
    )]
    public partial void LandingBlobOpenReadFailed(string containerName, string blobName, string error);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Copied malicious landing blob {SourceBlobName} to quarantine container {QuarantineContainer}/{QuarantineBlobName}"
    )]
    public partial void LandingBlobQuarantined(string sourceBlobName, string quarantineContainer, string quarantineBlobName);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to copy landing blob {SourceBlobName} to quarantine container {QuarantineContainer}: {Error}"
    )]
    public partial void LandingBlobQuarantineFailed(string sourceBlobName, string quarantineContainer, string error);
}
