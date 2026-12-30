using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence;

/// <summary>
/// Azure Blob Storage implementation of <see cref="IIdempotencyStore"/> storing immutable hashed
/// <c>Idempotency-Key</c> responses under <c>_idempotency/{scope}/{sha256}.json</c> (ADR 0036).
/// </summary>
public sealed class BlobIdempotencyStore(
    BlobServiceClient blobServiceClient,
    IOptions<BlobSubmissionRepositoryOptions> options,
    IStorageContainerEnsurer? containerEnsurer = null,
    TimeProvider? timeProvider = null
) : IIdempotencyStore
{
    private const string IdempotencyPrefix = "_idempotency/";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<Result<IdempotencyRecord?>> TryGetAsync(
        string scope,
        string ownerScopeKey,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return (IdempotencyRecord?)null;
        }

        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            var blobName = BuildBlobName(scope, ownerScopeKey, idempotencyKey);
            var download = await container.GetBlobClient(blobName).DownloadContentAsync(cancellationToken);
            if (download?.Value is null)
            {
                return (IdempotencyRecord?)null;
            }

            var record = JsonSerializer.Deserialize<IdempotencyRecord>(download.Value.Content.ToString(), JsonOptions);
            if (record is null || _timeProvider.GetUtcNow() >= record.ExpiresAtUtc)
            {
                return (IdempotencyRecord?)null;
            }

            return record;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return (IdempotencyRecord?)null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result> SaveAsync(
        string scope,
        string ownerScopeKey,
        string idempotencyKey,
        string requestFingerprint,
        string responseJson,
        TimeSpan ttl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return Result.Success();
        }

        try
        {
            var containerName = options.Value.PayloadContainerName;
            var container = containerEnsurer is not null
                ? await containerEnsurer.GetEnsuredContainerAsync(blobServiceClient, containerName, PublicAccessType.None, cancellationToken)
                : await EnsureFallbackAsync(containerName, cancellationToken);

            var now = _timeProvider.GetUtcNow();
            var keyHash = ComputeKeyHash(ownerScopeKey, idempotencyKey);
            var blobName = $"{IdempotencyPrefix}{SanitiseScope(scope)}/{keyHash}.json";
            var record = new IdempotencyRecord(
                Scope: SanitiseScope(scope),
                KeyHash: keyHash,
                RequestFingerprint: requestFingerprint,
                ResponseJson: responseJson,
                CreatedAtUtc: now,
                ExpiresAtUtc: now.Add(ttl > TimeSpan.Zero ? ttl : TimeSpan.FromHours(24)));

            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record, JsonOptions));
            using var stream = new MemoryStream(bytes);

            await container.GetBlobClient(blobName).UploadAsync(
                stream,
                new BlobUploadOptions
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                    Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }
                },
                cancellationToken);

            return Result.Success();
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            // Already written concurrently — idempotent no-op.
            return Result.Success();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    private async Task<BlobContainerClient> EnsureFallbackAsync(string containerName, CancellationToken cancellationToken)
    {
        var container = blobServiceClient.GetBlobContainerClient(containerName);
        await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);
        return container;
    }

    private static string BuildBlobName(string scope, string ownerScopeKey, string idempotencyKey)
        => $"{IdempotencyPrefix}{SanitiseScope(scope)}/{ComputeKeyHash(ownerScopeKey, idempotencyKey)}.json";

    private static string ComputeKeyHash(string ownerScopeKey, string idempotencyKey)
    {
        var material = $"{ownerScopeKey.Trim().ToLowerInvariant()}:{idempotencyKey.Trim()}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))).ToLowerInvariant();
    }

    private static string SanitiseScope(string scope)
        => SubmissionBlobPathResolver.SanitiseBlobPathSegment(string.IsNullOrWhiteSpace(scope) ? "default" : scope.Trim().ToLowerInvariant());
}
