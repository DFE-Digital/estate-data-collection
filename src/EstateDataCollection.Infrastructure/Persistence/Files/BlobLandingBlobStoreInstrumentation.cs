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
}
