using Azure;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence.Files;

/// <summary>
/// Public-only Landing Storage Account store implementation backed by <see cref="LandingBlobServiceClientProvider"/>.
/// Never registered on <c>EstateDataCollection.AzureFunctions.Admin</c>.
/// </summary>
public sealed class BlobLandingBlobStore(
    LandingBlobServiceClientProvider clientProvider,
    IOptions<LandingBlobStorageOptions> options,
    BlobLandingBlobStoreInstrumentation instrumentation
) : ILandingBlobStore
{
    public bool IsQuarantineConfigured => options.Value.IsQuarantineConfigured;

    public string BuildLandingBlobName(Guid submissionId, Guid fileId) =>
        SubmissionBlobPathResolver.BuildLandingBlobName(submissionId, fileId);

    public async Task<Result<bool>> DeleteLandingBlobAsync(
        string landingBlobName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(landingBlobName))
        {
            return false;
        }

        var clientResult = clientProvider.GetClient();
        if (clientResult.IsFailure)
        {
            return clientResult.Error;
        }

        var containerName = options.Value.ContainerName;
        try
        {
            var container = clientResult.Value.Client.GetBlobContainerClient(containerName);
            var blobClient = container.GetBlobClient(landingBlobName);
            var response = await blobClient.DeleteIfExistsAsync(
                DeleteSnapshotsOption.IncludeSnapshots,
                cancellationToken: cancellationToken);

            var deleted = response?.Value == true;
            instrumentation.LandingBlobDeleted(containerName, landingBlobName, deleted);
            return deleted;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return false;
        }
        catch (Exception ex)
        {
            instrumentation.LandingBlobDeleteFailed(containerName, landingBlobName, ex.Message);
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    public async Task<Result<bool>> LandingBlobExistsAsync(
        string landingBlobName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(landingBlobName))
        {
            return false;
        }

        var clientResult = clientProvider.GetClient();
        if (clientResult.IsFailure)
        {
            return clientResult.Error;
        }

        var containerName = options.Value.ContainerName;
        try
        {
            var container = clientResult.Value.Client.GetBlobContainerClient(containerName);
            var blobClient = container.GetBlobClient(landingBlobName);
            var response = await blobClient.ExistsAsync(cancellationToken);
            return response?.Value == true;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return false;
        }
        catch (Exception ex)
        {
            instrumentation.LandingBlobExistsFailed(containerName, landingBlobName, ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }
}
