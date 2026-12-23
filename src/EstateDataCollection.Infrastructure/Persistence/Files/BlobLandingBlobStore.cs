using Azure;
using Azure.Core;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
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
    private static readonly string[] StorageTokenScopes = ["https://storage.azure.com/.default"];

    public bool IsQuarantineConfigured => options.Value.IsQuarantineConfigured;

    public string BuildLandingBlobName(Guid submissionId, Guid fileId) =>
        SubmissionBlobPathResolver.BuildLandingBlobName(submissionId, fileId);

    public async Task<Result<LandingBlobOpenReadResult>> OpenReadWithETagAsync(
        string landingBlobName,
        string? expectedETag,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(landingBlobName))
        {
            return new LandingBlobOpenReadResult(Content: null, ContentLength: 0, ETag: null, IsNotFound: true);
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

            BlobRequestConditions? conditions = null;
            if (!string.IsNullOrWhiteSpace(expectedETag))
            {
                conditions = new BlobRequestConditions { IfMatch = NormaliseETag(expectedETag) };
            }

            var props = await blobClient.GetPropertiesAsync(conditions, cancellationToken);
            var openOptions = new BlobOpenReadOptions(allowModifications: false)
            {
                Conditions = conditions ?? new BlobRequestConditions { IfMatch = props.Value.ETag }
            };

            var stream = await blobClient.OpenReadAsync(openOptions, cancellationToken);
            return new LandingBlobOpenReadResult(
                Content: stream,
                ContentLength: props.Value.ContentLength,
                ETag: props.Value.ETag.ToString());
        }
        catch (RequestFailedException ex) when (ex.Status == 412)
        {
            instrumentation.LandingBlobETagMismatch(landingBlobName, expectedETag);
            return new LandingBlobOpenReadResult(
                Content: null,
                ContentLength: 0,
                ETag: null,
                IsETagMismatch: true);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return new LandingBlobOpenReadResult(
                Content: null,
                ContentLength: 0,
                ETag: null,
                IsNotFound: true);
        }
        catch (Exception ex)
        {
            instrumentation.LandingBlobOpenReadFailed(containerName, landingBlobName, ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<string?>> CopyToQuarantineAsync(
        string landingBlobName,
        string orgKey,
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken = default)
    {
        if (!IsQuarantineConfigured || string.IsNullOrWhiteSpace(landingBlobName))
        {
            return (string?)null;
        }

        var clientResult = clientProvider.GetClient();
        if (clientResult.IsFailure)
        {
            return clientResult.Error;
        }

        var landingContainerName = options.Value.ContainerName;
        var quarantineContainerName = options.Value.QuarantineContainerName!.Trim();
        var quarantineBlobName = SubmissionBlobPathResolver.BuildQuarantineBlobName(orgKey, submissionId, fileId);

        try
        {
            var (serviceClient, usesSharedKey) = clientResult.Value;
            var sourceContainer = serviceClient.GetBlobContainerClient(landingContainerName);
            var sourceBlob = sourceContainer.GetBlobClient(landingBlobName);

            if ((await sourceBlob.ExistsAsync(cancellationToken))?.Value != true)
            {
                return (string?)null;
            }

            var targetContainer = serviceClient.GetBlobContainerClient(quarantineContainerName);
            await targetContainer.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);

            var targetBlob = targetContainer.GetBlockBlobClient(quarantineBlobName);

            if (!usesSharedKey && clientProvider.Credential is not null)
            {
                var accessToken = await clientProvider.Credential.GetTokenAsync(
                    new TokenRequestContext(StorageTokenScopes),
                    cancellationToken);

                var copyOptions = new BlobCopyFromUriOptions
                {
                    SourceAuthentication = new HttpAuthorization("Bearer", accessToken.Token)
                };

                await targetBlob.SyncCopyFromUriAsync(sourceBlob.Uri, copyOptions, cancellationToken);
            }
            else
            {
                // Local Development / Azurite fallback (Shared Key / emulator): stream copy into quarantine container.
                await using var sourceStream = await sourceBlob.OpenReadAsync(
                    new BlobOpenReadOptions(allowModifications: false),
                    cancellationToken);
                await targetBlob.UploadAsync(sourceStream, cancellationToken: cancellationToken);
            }

            instrumentation.LandingBlobQuarantined(landingBlobName, quarantineContainerName, quarantineBlobName);
            return quarantineBlobName;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return (string?)null;
        }
        catch (Exception ex)
        {
            instrumentation.LandingBlobQuarantineFailed(landingBlobName, quarantineContainerName, ex.Message);
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    private static ETag NormaliseETag(string rawETag)
    {
        var trimmed = rawETag.Trim();
        if (!trimmed.StartsWith('"'))
        {
            trimmed = $"\"{trimmed.Trim('"')}\"";
        }

        return new ETag(trimmed);
    }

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
