using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence.Files;

/// <summary>
/// Production Entra ID User Delegation SAS generator for Landing Storage (ADR 0010, ADR 0023).
/// Caches a 2-hour <see cref="UserDelegationKey"/> in <see cref="IMemoryCache"/> for
/// <see cref="FileManagementOptions.UserDelegationKeyCacheMinutes"/> under a <see cref="SemaphoreSlim"/>
/// and mints HTTPS-only single-blob <c>Create | Write</c> SAS URIs pinned to <c>landing/{submissionId}/{fileId}</c>.
/// </summary>
public sealed class EntraUserDelegationSasGenerator(
    LandingBlobServiceClientProvider clientProvider,
    IOptions<LandingBlobStorageOptions> landingOptions,
    IOptions<FileManagementOptions> fileOptions,
    IMemoryCache memoryCache,
    SasTokenGeneratorInstrumentation instrumentation,
    TimeProvider? timeProvider = null
) : ISasTokenGenerator, IDisposable
{
    private const string CacheKeyPrefix = "edc:landing:user-delegation-key:";
    private static readonly TimeSpan KeyValidityDuration = TimeSpan.FromHours(2);
    private static readonly TimeSpan ClockSkewAllowance = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan KeyClockSkewAllowance = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _keyLock = new(1, 1);
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<Result<SasUploadToken>> GenerateUploadSasAsync(
        Guid submissionId,
        Guid fileId,
        string landingBlobName,
        CancellationToken cancellationToken = default)
    {
        var clientResult = clientProvider.GetClient();
        if (clientResult.IsFailure)
        {
            return clientResult.Error;
        }

        var (blobServiceClient, _) = clientResult.Value;
        return await GenerateUploadSasWithClientAsync(
            blobServiceClient,
            landingOptions.Value.ContainerName,
            submissionId,
            fileId,
            landingBlobName,
            cancellationToken);
    }

    public async Task<Result<SasUploadToken>> GenerateUploadSasWithClientAsync(
        BlobServiceClient blobServiceClient,
        string containerName,
        Guid submissionId,
        Guid fileId,
        string landingBlobName,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var now = _timeProvider.GetUtcNow();
            var sasExpiry = now.AddMinutes(fileOptions.Value.SasExpiryMinutes);
            var delegationKey = await GetOrRefreshUserDelegationKeyAsync(
                blobServiceClient,
                now,
                sasExpiry,
                cancellationToken);

            var sasBuilder = new BlobSasBuilder
            {
                BlobContainerName = containerName,
                BlobName = landingBlobName,
                Resource = "b",
                Protocol = SasProtocol.Https,
                StartsOn = now - ClockSkewAllowance,
                ExpiresOn = sasExpiry
            };
            sasBuilder.SetPermissions(BlobSasPermissions.Create | BlobSasPermissions.Write);

            var blobUri = blobServiceClient
                .GetBlobContainerClient(containerName)
                .GetBlobClient(landingBlobName)
                .Uri;

            var uriBuilder = new BlobUriBuilder(blobUri)
            {
                Sas = sasBuilder.ToSasQueryParameters(delegationKey, blobServiceClient.AccountName)
            };

            instrumentation.UploadSasMinted("EntraUserDelegation", submissionId, fileId, sasExpiry);

            return new SasUploadToken(
                UploadUrl: uriBuilder.ToUri(),
                ExpiresAtUtc: sasExpiry,
                HttpMethod: "PUT",
                RequiredHeaders: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["x-ms-blob-type"] = "BlockBlob"
                });
        }
        catch (Exception ex)
        {
            instrumentation.UploadSasMintFailed("EntraUserDelegation", submissionId, fileId, ex.Message);
            return Error.Unexpected(ErrorCodes.FileUploadInitFailed, new { ex.Message });
        }
    }

    private async Task<UserDelegationKey> GetOrRefreshUserDelegationKeyAsync(
        BlobServiceClient blobServiceClient,
        DateTimeOffset now,
        DateTimeOffset requiredUntilUtc,
        CancellationToken cancellationToken)
    {
        var cacheKey = $"{CacheKeyPrefix}{blobServiceClient.AccountName}";
        if (memoryCache.TryGetValue(cacheKey, out UserDelegationKey? cached) &&
            cached is not null &&
            cached.SignedExpiresOn > requiredUntilUtc.AddMinutes(1))
        {
            return cached;
        }

        await _keyLock.WaitAsync(cancellationToken);
        try
        {
            if (memoryCache.TryGetValue(cacheKey, out cached) &&
                cached is not null &&
                cached.SignedExpiresOn > requiredUntilUtc.AddMinutes(1))
            {
                return cached;
            }

            var keyStartsOn = now - KeyClockSkewAllowance;
            var keyExpiresOn = now + KeyValidityDuration;
            var response = await blobServiceClient.GetUserDelegationKeyAsync(
                startsOn: keyStartsOn,
                expiresOn: keyExpiresOn,
                cancellationToken: cancellationToken);

            var key = response.Value;
            var cacheMinutes = Math.Clamp(fileOptions.Value.UserDelegationKeyCacheMinutes, 5, 110);
            memoryCache.Set(cacheKey, key, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(cacheMinutes),
                Size = 1
            });
            instrumentation.UserDelegationKeyRefreshed(blobServiceClient.AccountName, key.SignedExpiresOn, cacheMinutes);
            return key;
        }
        finally
        {
            _keyLock.Release();
        }
    }

    public void Dispose()
    {
        _keyLock.Dispose();
    }
}
