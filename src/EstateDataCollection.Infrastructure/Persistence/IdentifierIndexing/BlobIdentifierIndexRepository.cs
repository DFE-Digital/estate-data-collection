using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Serialization;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;

public sealed class BlobIdentifierIndexRepository(
    BlobServiceClient blobServiceClient,
    IOptions<BlobSubmissionRepositoryOptions> options,
    IStorageContainerEnsurer? containerEnsurer = null
) : IIdentifierIndexRepository
{
    private const int MaxRetries = 4;
    private const int MaxSiblingDraftChunks = 200;

    private readonly ConcurrentDictionary<string, bool> _ensuredContainers = new(StringComparer.Ordinal);

    public async Task<Result> UpsertEntryAsync(
        string identifierType,
        string identifierValue,
        IdentifierIndexEntry entry,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(identifierValue))
        {
            return Result.Success();
        }

        try
        {
            var containerName = options.Value.PayloadContainerName;
            BlobContainerClient container;
            if (containerEnsurer is not null)
            {
                container = await containerEnsurer.GetEnsuredContainerAsync(blobServiceClient, containerName, PublicAccessType.None, cancellationToken);
            }
            else
            {
                container = blobServiceClient.GetBlobContainerClient(containerName);
                if (!_ensuredContainers.ContainsKey(containerName))
                {
                    await container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
                    _ensuredContainers.TryAdd(containerName, true);
                }
            }

            var blobName = ResolveIndexBlobName(identifierType, identifierValue);
            var blobClient = container.GetBlobClient(blobName);
            var normalizedType = string.IsNullOrWhiteSpace(identifierType) ? "URN" : identifierType.Trim();
            var normalizedValue = identifierValue.Trim();

            for (var attempt = 0; attempt < MaxRetries; attempt++)
            {
                ETag? existingETag = null;
                List<IdentifierIndexEntry> entries = [];

                // Skip redundant ExistsAsync round-trip; attempt direct download and treat 404 as new index blob.
                try
                {
                    var download = await blobClient.DownloadContentAsync(cancellationToken);
                    if (download?.Value is not null)
                    {
                        existingETag = download.Value.Details?.ETag;
                        var existingDoc = JsonSerializer.Deserialize(
                            download.Value.Content.ToString(),
                            IndentedPersistenceJsonSerializerContext.Default.IdentifierIndexDocument);
                        if (existingDoc?.Submissions is { Count: > 0 })
                        {
                            entries.AddRange(existingDoc.Submissions);
                        }
                    }
                }
                catch (RequestFailedException ex) when (ex.Status == 404)
                {
                    // New index document
                }

                entries.RemoveAll(e => e.SubmissionId == entry.SubmissionId);
                entries.Add(entry);
                entries.Sort((a, b) => b.UpdatedAtUtc.CompareTo(a.UpdatedAtUtc));

                var doc = new IdentifierIndexDocument(
                    IdentifierType: normalizedType,
                    IdentifierValue: normalizedValue,
                    UpdatedAtUtc: DateTimeOffset.UtcNow,
                    Submissions: entries);

                var json = JsonSerializer.Serialize(doc, IndentedPersistenceJsonSerializerContext.Default.IdentifierIndexDocument);
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

                var uploadOptions = new BlobUploadOptions
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                    Conditions = existingETag.HasValue
                        ? new BlobRequestConditions { IfMatch = existingETag.Value }
                        : new BlobRequestConditions { IfNoneMatch = ETag.All }
                };

                try
                {
                    await blobClient.UploadAsync(stream, uploadOptions, cancellationToken);
                    return Result.Success();
                }
                catch (RequestFailedException ex) when (
                    attempt < MaxRetries - 1 &&
                    (ex.Status == (int)HttpStatusCode.PreconditionFailed || ex.Status == (int)HttpStatusCode.Conflict))
                {
                    // Retry optimistic concurrency collision cleanly
                }
            }

            return Error.Failure(ErrorCodes.StorageUploadFailed, new { Message = DomainMessages.ConcurrentIdentifierIndexConflict(blobName) });
        }
        catch (Exception ex)
        {
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    public async Task<Result<IReadOnlyList<IdentifierIndexEntry>>> GetEntriesAsync(
        string identifierType,
        string identifierValue,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(identifierValue))
        {
            return Array.Empty<IdentifierIndexEntry>();
        }

        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            var blobName = ResolveIndexBlobName(identifierType, identifierValue);
            var blobClient = container.GetBlobClient(blobName);

            var download = await blobClient.DownloadContentAsync(cancellationToken);
            if (download?.Value is null)
            {
                return Array.Empty<IdentifierIndexEntry>();
            }

            var doc = JsonSerializer.Deserialize(
                download.Value.Content.ToString(),
                IndentedPersistenceJsonSerializerContext.Default.IdentifierIndexDocument);
            return doc?.Submissions?.ToArray() ?? Array.Empty<IdentifierIndexEntry>();
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return Array.Empty<IdentifierIndexEntry>();
        }
        catch (Exception ex)
        {
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public Task<Result<string?>> ReadSiblingPayloadAsync(
        IdentifierIndexEntry entry,
        CancellationToken cancellationToken = default)
    {
        return ReadSiblingPayloadAsync(entry, keyedArrayRules: null, cancellationToken);
    }

    public async Task<Result<string?>> ReadSiblingPayloadAsync(
        IdentifierIndexEntry entry,
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (entry.Status == SubmissionLifecycleState.Finalised)
            {
                var processedContainer = blobServiceClient.GetBlobContainerClient(options.Value.ProcessedContainerName);
                if ((await processedContainer.ExistsAsync(cancellationToken))?.Value == true)
                {
                    string? bundlePayloadPath = null;
                    if (!string.IsNullOrWhiteSpace(entry.ProcessedBundlePrefix))
                    {
                        bundlePayloadPath = SubmissionBlobPathResolver.BuildProcessedPayloadBlobName(entry.ProcessedBundlePrefix);
                        var bundleBlob = processedContainer.GetBlobClient(bundlePayloadPath);
                        if ((await bundleBlob.ExistsAsync(cancellationToken))?.Value == true)
                        {
                            var dl = await bundleBlob.DownloadContentAsync(cancellationToken);
                            return dl.Value.Content.ToString();
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(entry.PayloadPath) &&
                        !string.Equals(entry.PayloadPath, bundlePayloadPath, StringComparison.OrdinalIgnoreCase))
                    {
                        var directBlob = processedContainer.GetBlobClient(entry.PayloadPath);
                        if ((await directBlob.ExistsAsync(cancellationToken))?.Value == true)
                        {
                            var dl = await directBlob.DownloadContentAsync(cancellationToken);
                            return dl.Value.Content.ToString();
                        }
                    }
                }
            }

            // Read draft payload (parallel bounded chunk download + schema-aware keyed-array merge)
            var payloadContainer = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            if ((await payloadContainer.ExistsAsync(cancellationToken))?.Value != true)
            {
                return Result<string?>.Success(null);
            }

            var draftPrefix = SubmissionBlobPathResolver.ResolveDraftPrefix(options.Value.DraftBlobPrefixFormat, entry.SubmissionId);
            var chunkBlobs = new List<BlobItem>();
            await foreach (var item in payloadContainer.GetBlobsAsync(
                traits: BlobTraits.None,
                states: BlobStates.None,
                prefix: draftPrefix,
                cancellationToken: cancellationToken))
            {
                if (!item.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                chunkBlobs.Add(item);
                if (chunkBlobs.Count >= MaxSiblingDraftChunks)
                {
                    break;
                }
            }

            if (chunkBlobs.Count > 0)
            {
                var downloadedChunks = new ConcurrentBag<SubmissionDraftItem>();
                await Parallel.ForEachAsync(
                    chunkBlobs,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = 8,
                        CancellationToken = cancellationToken
                    },
                    async (item, ct) =>
                    {
                        var chunkBlob = payloadContainer.GetBlobClient(item.Name);
                        var dl = await chunkBlob.DownloadContentAsync(ct);
                        var content = dl.Value.Content.ToString();
                        var ts = item.Properties.CreatedOn ?? item.Properties.LastModified ?? DateTimeOffset.UtcNow;
                        downloadedChunks.Add(new SubmissionDraftItem(item.Name, ts, content, Encoding.UTF8.GetByteCount(content)));
                    });

                var ordered = downloadedChunks
                    .OrderBy(c => c.BlobName, StringComparer.Ordinal)
                    .ToList();

                var merged = keyedArrayRules is { Count: > 0 }
                    ? DraftPayloadMerger.Merge(ordered, keyedArrayRules)
                    : DraftPayloadMerger.Merge(ordered);
                if (merged.IsSuccess)
                {
                    return merged.Value;
                }
            }

            var fallbackDraftPath = !string.IsNullOrWhiteSpace(entry.PayloadPath) && !entry.PayloadPath.Contains("schema=", StringComparison.OrdinalIgnoreCase)
                ? entry.PayloadPath
                : options.Value.PayloadBlobNameFormat.FormatWith(new { submissionId = entry.SubmissionId });

            var draftBlob = payloadContainer.GetBlobClient(fallbackDraftPath);
            if ((await draftBlob.ExistsAsync(cancellationToken))?.Value == true)
            {
                var dl = await draftBlob.DownloadContentAsync(cancellationToken);
                return dl.Value.Content.ToString();
            }

            return Result<string?>.Success(null);
        }
        catch (Exception ex)
        {
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    internal string ResolveIndexBlobName(string identifierType, string identifierValue)
    {
        var prefix = options.Value.IdentifierIndexPrefix.TrimStart('/');
        if (!prefix.EndsWith('/'))
        {
            prefix += "/";
        }

        var rawType = string.IsNullOrWhiteSpace(identifierType) ? "urn" : identifierType.Trim().ToLowerInvariant();
        var safeType = SubmissionBlobPathResolver.SanitiseBlobPathSegment(rawType);
        var safeValue = SubmissionBlobPathResolver.SanitiseBlobPathSegment(identifierValue.Trim());
        return $"{prefix}{safeType}/{safeValue}.json";
    }
}
