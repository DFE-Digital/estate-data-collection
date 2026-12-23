using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence.Files;

/// <summary>
/// Local Development &amp; Testing SAS generator for Azurite (which does not support Entra ID User Delegation Keys).
/// Strictly gated behind <c>Development</c> or <c>Testing</c> host environments; fails closed with HTTP 503
/// in any hosted environment.
/// </summary>
public sealed class AzuriteSharedKeySasGenerator(
    LandingBlobServiceClientProvider clientProvider,
    IOptions<LandingBlobStorageOptions> landingOptions,
    IOptions<FileManagementOptions> fileOptions,
    IHostEnvironment hostEnvironment,
    SasTokenGeneratorInstrumentation instrumentation,
    TimeProvider? timeProvider = null
) : ISasTokenGenerator
{
    private static readonly TimeSpan ClockSkewAllowance = TimeSpan.FromMinutes(2);
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<Result<SasUploadToken>> GenerateUploadSasAsync(
        Guid submissionId,
        Guid fileId,
        string landingBlobName,
        CancellationToken cancellationToken = default)
    {
        if (!hostEnvironment.IsDevelopment() && !hostEnvironment.IsEnvironment("Testing"))
        {
            return Error.ServiceUnavailable(
                ErrorCodes.FileStorageNotConfigured,
                new
                {
                    Message = "AzuriteSharedKeySasGenerator is strictly restricted to Development and Testing environments."
                });
        }

        var clientResult = clientProvider.GetClient();
        if (clientResult.IsFailure)
        {
            return clientResult.Error;
        }

        try
        {
            var (blobServiceClient, _) = clientResult.Value;
            var containerName = landingOptions.Value.ContainerName;
            var container = blobServiceClient.GetBlobContainerClient(containerName);
            await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);

            var blobClient = container.GetBlobClient(landingBlobName);
            if (!blobClient.CanGenerateSasUri)
            {
                return Error.ServiceUnavailable(
                    ErrorCodes.FileStorageNotConfigured,
                    new { Message = "Landing BlobClient cannot generate Shared Key SAS URIs." });
            }

            var now = _timeProvider.GetUtcNow();
            var expiresAtUtc = now.AddMinutes(fileOptions.Value.SasExpiryMinutes);

            var sasBuilder = new BlobSasBuilder
            {
                BlobContainerName = containerName,
                BlobName = landingBlobName,
                Resource = "b",
                Protocol = SasProtocol.HttpsAndHttp,
                StartsOn = now - ClockSkewAllowance,
                ExpiresOn = expiresAtUtc
            };
            sasBuilder.SetPermissions(BlobSasPermissions.Create | BlobSasPermissions.Write);

            var uploadUri = blobClient.GenerateSasUri(sasBuilder);
            instrumentation.UploadSasMinted("AzuriteSharedKey", submissionId, fileId, expiresAtUtc);

            return new SasUploadToken(
                UploadUrl: uploadUri,
                ExpiresAtUtc: expiresAtUtc,
                HttpMethod: "PUT",
                RequiredHeaders: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["x-ms-blob-type"] = "BlockBlob"
                });
        }
        catch (Exception ex)
        {
            instrumentation.UploadSasMintFailed("AzuriteSharedKey", submissionId, fileId, ex.Message);
            return Error.Unexpected(ErrorCodes.FileUploadInitFailed, new { ex.Message });
        }
    }
}
