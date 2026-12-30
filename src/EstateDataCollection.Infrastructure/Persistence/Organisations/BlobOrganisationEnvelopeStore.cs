using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence.Organisations;

/// <summary>
/// Core Storage implementation of <see cref="IOrganisationEnvelopeStore"/> backed by
/// <c>organisations/envelopes/{orgKey}.json</c> with ETag optimistic concurrency and short-TTL
/// <see cref="IMemoryCache"/> lookup for Public middleware actor resolution.
/// </summary>
public sealed class BlobOrganisationEnvelopeStore(
    BlobServiceClient blobServiceClient,
    IOptions<BlobSubmissionRepositoryOptions> options,
    BlobOrganisationEnvelopeStoreInstrumentation instrumentation,
    IMemoryCache? memoryCache = null
) : IOrganisationEnvelopeStore
{
    private static readonly TimeSpan SnapshotCacheDuration = TimeSpan.FromSeconds(60);
    private readonly SemaphoreSlim _cacheLoadLock = new(1, 1);
    private readonly ConcurrentDictionary<string, bool> _ensuredContainers = new(StringComparer.Ordinal);

    private sealed record CachedOrganisationSnapshot(
        IReadOnlyList<OrganisationEnvelopeRecord> Records,
        FrozenDictionary<string, OrganisationEnvelopeRecord> CandidateIndex);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    public async Task<Result<OrganisationEnvelopeRecord?>> GetAsync(
        string orgKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(orgKey))
        {
            return (OrganisationEnvelopeRecord?)null;
        }

        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.OrganisationsContainerName);
            var blobName = SubmissionBlobPathResolver.BuildOrganisationEnvelopeBlobName(orgKey);
            var blob = container.GetBlobClient(blobName);
            var download = await blob.DownloadContentAsync(cancellationToken);
            if (download?.Value is null)
            {
                return (OrganisationEnvelopeRecord?)null;
            }

            var envelope = JsonSerializer.Deserialize<OrganisationEnvelope>(
                download.Value.Content.ToString(),
                JsonOptions);

            return envelope is null
                ? null
                : new OrganisationEnvelopeRecord(envelope, download.Value.Details.ETag.ToString());
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return (OrganisationEnvelopeRecord?)null;
        }
        catch (Exception ex)
        {
            instrumentation.OrganisationEnvelopeReadFailed(orgKey, ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<OrganisationEnvelopeRecord?>> FindByActorIdAsync(
        IEnumerable<string> candidateActorIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidateActorIds);

        var candidates = candidateActorIds
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (candidates.Count == 0)
        {
            return (OrganisationEnvelopeRecord?)null;
        }

        var snapshotResult = await LoadSnapshotCachedAsync(cancellationToken);
        if (snapshotResult.IsFailure)
        {
            return snapshotResult.Error;
        }

        var snapshot = snapshotResult.Value;
        if (snapshot.Records.Count == 0)
        {
            return (OrganisationEnvelopeRecord?)null;
        }

        foreach (var candidate in candidates)
        {
            if (snapshot.CandidateIndex.TryGetValue(candidate, out var directMatch))
            {
                return directMatch;
            }

            var normalisedOrgKey = OrganisationEnvelope.NormaliseOrgKey(candidate);
            if (!string.Equals(normalisedOrgKey, candidate, StringComparison.OrdinalIgnoreCase) &&
                snapshot.CandidateIndex.TryGetValue(normalisedOrgKey, out var normalisedMatch))
            {
                return normalisedMatch;
            }
        }

        return (OrganisationEnvelopeRecord?)null;
    }

    public async Task<Result<OrganisationEnvelopeRecord>> SaveAsync(
        OrganisationEnvelope envelope,
        string? expectedETag = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var normalised = envelope.Normalise();
        var validation = normalised.ValidateDefinition();
        if (validation.IsFailure)
        {
            return validation.Error;
        }

        var blobName = SubmissionBlobPathResolver.BuildOrganisationEnvelopeBlobName(normalised.OrgKey);

        try
        {
            var containerName = options.Value.OrganisationsContainerName;
            var container = blobServiceClient.GetBlobContainerClient(containerName);
            if (!_ensuredContainers.ContainsKey(containerName))
            {
                await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);
                _ensuredContainers.TryAdd(containerName, true);
            }

            var blob = container.GetBlobClient(blobName);
            var payloadBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalised, JsonOptions));
            using var stream = new MemoryStream(payloadBytes);

            var conditions = !string.IsNullOrWhiteSpace(expectedETag)
                ? new BlobRequestConditions { IfMatch = new ETag(expectedETag) }
                : new BlobRequestConditions { IfNoneMatch = ETag.All };

            var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["org_key"] = normalised.OrgKey,
                ["org_status"] = normalised.Status.ToString()
            };

            var response = await blob.UploadAsync(
                stream,
                new BlobUploadOptions
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                    Metadata = metadata,
                    Conditions = conditions
                },
                cancellationToken);

            InvalidateCache();

            instrumentation.OrganisationEnvelopeSaved(
                normalised.OrgKey,
                normalised.Status.ToString(),
                blobName);

            return new OrganisationEnvelopeRecord(normalised, response.Value.ETag.ToString());
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            instrumentation.OrganisationEnvelopeConflict(normalised.OrgKey, blobName, ex.Message);
            return Error.Conflict(
                "Organisation.EnvelopeConflict",
                $"Concurrency conflict saving organisation envelope '{normalised.OrgKey}'.");
        }
        catch (Exception ex)
        {
            instrumentation.OrganisationEnvelopeSaveFailed(normalised.OrgKey, ex.Message);
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    public async Task<Result<IReadOnlyList<OrganisationEnvelope>>> ListAsync(
        OrganisationStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var recordsResult = await LoadAllRecordsUncachedAsync(status, cancellationToken);
            if (recordsResult.IsFailure)
            {
                return recordsResult.Error;
            }

            IReadOnlyList<OrganisationEnvelope> ordered = recordsResult.Value
                .Select(r => r.Envelope)
                .OrderBy(e => e.OrgKey, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return Result<IReadOnlyList<OrganisationEnvelope>>.Success(ordered);
        }
        catch (Exception ex)
        {
            instrumentation.OrganisationEnvelopeReadFailed("list", ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    private async Task<Result<CachedOrganisationSnapshot>> LoadSnapshotCachedAsync(
        CancellationToken cancellationToken)
    {
        var cacheKey = BuildCacheKey();
        if (memoryCache is not null &&
            memoryCache.TryGetValue(cacheKey, out CachedOrganisationSnapshot? cached) &&
            cached is not null)
        {
            return Result<CachedOrganisationSnapshot>.Success(cached);
        }

        await _cacheLoadLock.WaitAsync(cancellationToken);
        try
        {
            if (memoryCache is not null &&
                memoryCache.TryGetValue(cacheKey, out cached) &&
                cached is not null)
            {
                return Result<CachedOrganisationSnapshot>.Success(cached);
            }

            var loaded = await LoadAllRecordsUncachedAsync(statusFilter: null, cancellationToken);
            if (loaded.IsFailure)
            {
                return loaded.Error;
            }

            var snapshot = BuildSnapshotIndex(loaded.Value);
            if (memoryCache is not null)
            {
                memoryCache.Set(cacheKey, snapshot, new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = SnapshotCacheDuration,
                    Size = 1
                });
            }

            return Result<CachedOrganisationSnapshot>.Success(snapshot);
        }
        finally
        {
            _cacheLoadLock.Release();
        }
    }

    private static CachedOrganisationSnapshot BuildSnapshotIndex(IReadOnlyList<OrganisationEnvelopeRecord> records)
    {
        var index = new Dictionary<string, OrganisationEnvelopeRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in records)
        {
            var env = record.Envelope;
            if (!string.IsNullOrWhiteSpace(env.OrgKey))
            {
                index.TryAdd(env.OrgKey, record);
                var normalised = OrganisationEnvelope.NormaliseOrgKey(env.OrgKey);
                if (!string.IsNullOrWhiteSpace(normalised))
                {
                    index.TryAdd(normalised, record);
                }
            }

            if (!string.IsNullOrWhiteSpace(env.ExternalOrganisationId))
            {
                index.TryAdd(env.ExternalOrganisationId, record);
            }

            foreach (var actorId in env.BoundActorIds)
            {
                if (!string.IsNullOrWhiteSpace(actorId))
                {
                    index.TryAdd(actorId, record);
                }
            }
        }

        return new CachedOrganisationSnapshot(records, index.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase));
    }

    private async Task<Result<IReadOnlyList<OrganisationEnvelopeRecord>>> LoadAllRecordsUncachedAsync(
        OrganisationStatus? statusFilter,
        CancellationToken cancellationToken)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.OrganisationsContainerName);
            if (!(await container.ExistsAsync(cancellationToken)).Value)
            {
                return Result<IReadOnlyList<OrganisationEnvelopeRecord>>.Success(Array.Empty<OrganisationEnvelopeRecord>());
            }

            var prefix = SubmissionBlobPathResolver.ResolveOrganisationEnvelopesPrefix();
            var candidateBlobNames = new List<string>();

            await foreach (var item in container.GetBlobsAsync(
                traits: BlobTraits.Metadata,
                states: BlobStates.None,
                prefix: prefix,
                cancellationToken: cancellationToken))
            {
                if (!item.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (statusFilter.HasValue &&
                    item.Metadata is not null &&
                    item.Metadata.TryGetValue("org_status", out var metaStatus) &&
                    Enum.TryParse<OrganisationStatus>(metaStatus, ignoreCase: true, out var parsedMetaStatus) &&
                    parsedMetaStatus != statusFilter.Value)
                {
                    continue;
                }

                candidateBlobNames.Add(item.Name);
            }

            if (candidateBlobNames.Count == 0)
            {
                return Result<IReadOnlyList<OrganisationEnvelopeRecord>>.Success(Array.Empty<OrganisationEnvelopeRecord>());
            }

            var downloaded = new ConcurrentBag<(string BlobName, OrganisationEnvelopeRecord Record)>();
            await Parallel.ForEachAsync(
                candidateBlobNames,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = 16,
                    CancellationToken = cancellationToken
                },
                async (blobName, ct) =>
                {
                    var blob = container.GetBlobClient(blobName);
                    try
                    {
                        var download = await blob.DownloadContentAsync(ct);
                        if (download?.Value is null)
                        {
                            return;
                        }

                        var envelope = JsonSerializer.Deserialize<OrganisationEnvelope>(
                            download.Value.Content.ToString(),
                            JsonOptions);
                        if (envelope is null)
                        {
                            return;
                        }

                        if (statusFilter.HasValue && envelope.Status != statusFilter.Value)
                        {
                            return;
                        }

                        downloaded.Add((blobName, new OrganisationEnvelopeRecord(envelope, download.Value.Details.ETag.ToString())));
                    }
                    catch (RequestFailedException ex) when (ex.Status == 404)
                    {
                        // Blob deleted concurrently while enumerating
                    }
                });

            var results = downloaded
                .OrderBy(x => x.BlobName, StringComparer.Ordinal)
                .Select(x => x.Record)
                .ToList();

            return Result<IReadOnlyList<OrganisationEnvelopeRecord>>.Success(results);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return Result<IReadOnlyList<OrganisationEnvelopeRecord>>.Success(Array.Empty<OrganisationEnvelopeRecord>());
        }
        catch (Exception ex)
        {
            instrumentation.OrganisationEnvelopeReadFailed("scan", ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    private string BuildCacheKey() => $"edc:org-envelopes:{options.Value.OrganisationsContainerName}";

    private void InvalidateCache() => memoryCache?.Remove(BuildCacheKey());
}
