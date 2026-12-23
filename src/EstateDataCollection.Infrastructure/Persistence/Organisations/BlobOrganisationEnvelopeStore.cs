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

        var snapshotResult = await LoadAllRecordsCachedAsync(cancellationToken);
        if (snapshotResult.IsFailure)
        {
            return snapshotResult.Error;
        }

        var records = snapshotResult.Value;
        if (records.Count == 0)
        {
            return (OrganisationEnvelopeRecord?)null;
        }

        foreach (var candidate in candidates)
        {
            var match = records.FirstOrDefault(r => r.Envelope.MatchesCandidate(candidate));
            if (match is not null)
            {
                return match;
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
            var container = blobServiceClient.GetBlobContainerClient(options.Value.OrganisationsContainerName);
            await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);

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

    private async Task<Result<IReadOnlyList<OrganisationEnvelopeRecord>>> LoadAllRecordsCachedAsync(
        CancellationToken cancellationToken)
    {
        var cacheKey = BuildCacheKey();
        if (memoryCache is not null &&
            memoryCache.TryGetValue(cacheKey, out IReadOnlyList<OrganisationEnvelopeRecord>? cached) &&
            cached is not null)
        {
            return Result<IReadOnlyList<OrganisationEnvelopeRecord>>.Success(cached);
        }

        var loaded = await LoadAllRecordsUncachedAsync(statusFilter: null, cancellationToken);
        if (loaded.IsSuccess && memoryCache is not null)
        {
            memoryCache.Set(cacheKey, loaded.Value, SnapshotCacheDuration);
        }

        return loaded;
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
            var results = new List<OrganisationEnvelopeRecord>();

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

                var blob = container.GetBlobClient(item.Name);
                try
                {
                    var download = await blob.DownloadContentAsync(cancellationToken);
                    if (download?.Value is null)
                    {
                        continue;
                    }

                    var envelope = JsonSerializer.Deserialize<OrganisationEnvelope>(
                        download.Value.Content.ToString(),
                        JsonOptions);
                    if (envelope is null)
                    {
                        continue;
                    }

                    if (statusFilter.HasValue && envelope.Status != statusFilter.Value)
                    {
                        continue;
                    }

                    results.Add(new OrganisationEnvelopeRecord(envelope, download.Value.Details.ETag.ToString()));
                }
                catch (RequestFailedException ex) when (ex.Status == 404)
                {
                    // Blob deleted concurrently while enumerating
                }
            }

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
