using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence.Files;

/// <summary>
/// Core Storage implementation of <see cref="IOrganisationSecurityFlagStore"/>.
/// Appends immutable incident records with <c>IfNoneMatch = *</c> and updates <c>summary.json</c>
/// with an ETag optimistic-concurrency retry loop (ADR 0023, ADR 0033).
/// </summary>
public sealed class BlobOrganisationSecurityFlagStore(
    BlobServiceClient blobServiceClient,
    IOptions<BlobSubmissionRepositoryOptions> options,
    BlobOrganisationSecurityFlagStoreInstrumentation instrumentation
) : IOrganisationSecurityFlagStore
{
    private const int MaxSummaryRetries = 5;
    private const int MaxRecentMalwareNames = 20;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    public async Task<Result<string>> AppendFlagAsync(
        OrganisationSecurityFlag flag,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(flag);

        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.OrganisationsContainerName);
            await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);

            var flagBlobName = SubmissionBlobPathResolver.BuildOrganisationSecurityFlagBlobName(
                flag.OrgKey,
                flag.OccurredAtUtc,
                flag.EventId);

            var flagBlob = container.GetBlobClient(flagBlobName);
            var flagBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(flag, JsonOptions));
            using var stream = new MemoryStream(flagBytes);

            await flagBlob.UploadAsync(
                stream,
                new BlobUploadOptions
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                    Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }
                },
                cancellationToken);

            instrumentation.SecurityFlagRecorded(
                flag.EventId,
                flag.OrgKey,
                flag.SubmissionId,
                flag.FileId,
                flagBlobName);

            await UpdateSummaryWithRetryAsync(container, flag, cancellationToken);

            return flagBlobName;
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            // EventId already recorded (idempotent Event Grid replay).
            var existingName = SubmissionBlobPathResolver.BuildOrganisationSecurityFlagBlobName(
                flag.OrgKey,
                flag.OccurredAtUtc,
                flag.EventId);
            return existingName;
        }
        catch (Exception ex)
        {
            instrumentation.SecurityFlagRecordFailed(flag.EventId, flag.OrgKey, ex.Message);
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    public async Task<Result<OrganisationSecurityFlagSummary?>> GetSummaryAsync(
        string orgKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(orgKey))
        {
            return (OrganisationSecurityFlagSummary?)null;
        }

        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.OrganisationsContainerName);
            var blobName = SubmissionBlobPathResolver.BuildOrganisationSecurityFlagSummaryBlobName(orgKey);
            var blob = container.GetBlobClient(blobName);
            var download = await blob.DownloadContentAsync(cancellationToken);
            if (download?.Value is null)
            {
                return (OrganisationSecurityFlagSummary?)null;
            }

            return JsonSerializer.Deserialize<OrganisationSecurityFlagSummary>(
                download.Value.Content.ToString(),
                JsonOptions);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return (OrganisationSecurityFlagSummary?)null;
        }
        catch (Exception ex)
        {
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<IReadOnlyList<OrganisationSecurityFlagSummary>>> ListSummariesAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.OrganisationsContainerName);
            var exists = await container.ExistsAsync(cancellationToken);
            if (exists?.Value != true)
            {
                return Array.Empty<OrganisationSecurityFlagSummary>();
            }

            var prefix = SubmissionBlobPathResolver.ResolveAllOrganisationSecurityFlagsPrefix();
            var summaries = new List<OrganisationSecurityFlagSummary>();

            await foreach (var blobItem in container.GetBlobsAsync(
                traits: BlobTraits.None,
                states: BlobStates.None,
                prefix: prefix,
                cancellationToken: cancellationToken))
            {
                if (!blobItem.Name.EndsWith("/summary.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    var blob = container.GetBlobClient(blobItem.Name);
                    var download = await blob.DownloadContentAsync(cancellationToken);
                    if (download?.Value is null)
                    {
                        continue;
                    }

                    var summary = JsonSerializer.Deserialize<OrganisationSecurityFlagSummary>(
                        download.Value.Content.ToString(),
                        JsonOptions);

                    if (summary is not null)
                    {
                        summaries.Add(summary);
                    }
                }
                catch (RequestFailedException ex) when (ex.Status == 404)
                {
                    // Concurrent removal during enumeration.
                }
            }

            return summaries
                .OrderByDescending(s => s.LastIncidentAtUtc)
                .ThenByDescending(s => s.TotalIncidents)
                .ThenBy(s => s.OrgKey, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            instrumentation.SecurityFlagsListFailed("summaries", ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<IReadOnlyList<OrganisationSecurityFlag>>> ListFlagsAsync(
        string orgKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(orgKey))
        {
            return Array.Empty<OrganisationSecurityFlag>();
        }

        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.OrganisationsContainerName);
            var exists = await container.ExistsAsync(cancellationToken);
            if (exists?.Value != true)
            {
                return Array.Empty<OrganisationSecurityFlag>();
            }

            var prefix = SubmissionBlobPathResolver.ResolveOrganisationSecurityFlagsPrefix(orgKey);
            var flags = new List<OrganisationSecurityFlag>();

            await foreach (var blobItem in container.GetBlobsAsync(
                traits: BlobTraits.None,
                states: BlobStates.None,
                prefix: prefix,
                cancellationToken: cancellationToken))
            {
                if (!blobItem.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                    blobItem.Name.EndsWith("/summary.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    var blob = container.GetBlobClient(blobItem.Name);
                    var download = await blob.DownloadContentAsync(cancellationToken);
                    if (download?.Value is null)
                    {
                        continue;
                    }

                    var flag = JsonSerializer.Deserialize<OrganisationSecurityFlag>(
                        download.Value.Content.ToString(),
                        JsonOptions);

                    if (flag is not null)
                    {
                        flags.Add(flag);
                    }
                }
                catch (RequestFailedException ex) when (ex.Status == 404)
                {
                    // Concurrent removal during enumeration.
                }
            }

            return flags
                .OrderByDescending(f => f.OccurredAtUtc)
                .ThenByDescending(f => f.EventId)
                .ToArray();
        }
        catch (Exception ex)
        {
            instrumentation.SecurityFlagsListFailed(orgKey, ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    private async Task UpdateSummaryWithRetryAsync(
        BlobContainerClient container,
        OrganisationSecurityFlag flag,
        CancellationToken cancellationToken)
    {
        var summaryBlobName = SubmissionBlobPathResolver.BuildOrganisationSecurityFlagSummaryBlobName(flag.OrgKey);
        var summaryBlob = container.GetBlobClient(summaryBlobName);

        for (var attempt = 1; attempt <= MaxSummaryRetries; attempt++)
        {
            OrganisationSecurityFlagSummary? existing = null;
            ETag? existingETag = null;

            try
            {
                var download = await summaryBlob.DownloadContentAsync(cancellationToken);
                if (download?.Value is not null)
                {
                    existing = JsonSerializer.Deserialize<OrganisationSecurityFlagSummary>(
                        download.Value.Content.ToString(),
                        JsonOptions);
                    existingETag = download.Value.Details?.ETag;
                }
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                existing = null;
                existingETag = null;
            }

            var mergedMalware = new List<string>();
            if (existing?.RecentMalwareNames is { Count: > 0 })
            {
                mergedMalware.AddRange(existing.RecentMalwareNames);
            }

            if (flag.MalwareNamesFound is { Count: > 0 })
            {
                foreach (var name in flag.MalwareNamesFound)
                {
                    if (!string.IsNullOrWhiteSpace(name) &&
                        !mergedMalware.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        mergedMalware.Add(name.Trim());
                    }
                }
            }

            if (mergedMalware.Count > MaxRecentMalwareNames)
            {
                mergedMalware = mergedMalware.TakeLast(MaxRecentMalwareNames).ToList();
            }

            var updated = new OrganisationSecurityFlagSummary
            {
                OrgKey = SubmissionBlobPathResolver.SanitiseOrganisationKeySegment(flag.OrgKey),
                TotalIncidents = (existing?.TotalIncidents ?? 0) + 1,
                FirstIncidentAtUtc = existing is not null && existing.FirstIncidentAtUtc < flag.OccurredAtUtc
                    ? existing.FirstIncidentAtUtc
                    : flag.OccurredAtUtc,
                LastIncidentAtUtc = existing is not null && existing.LastIncidentAtUtc > flag.OccurredAtUtc
                    ? existing.LastIncidentAtUtc
                    : flag.OccurredAtUtc,
                LastEventId = flag.EventId,
                LastSubmissionId = flag.SubmissionId,
                LastFileId = flag.FileId,
                RecentMalwareNames = mergedMalware
            };

            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(updated, JsonOptions));
            using var stream = new MemoryStream(bytes);

            var conditions = existingETag.HasValue
                ? new BlobRequestConditions { IfMatch = existingETag.Value }
                : new BlobRequestConditions { IfNoneMatch = ETag.All };

            try
            {
                await summaryBlob.UploadAsync(
                    stream,
                    new BlobUploadOptions
                    {
                        HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                        Conditions = conditions
                    },
                    cancellationToken);
                return;
            }
            catch (RequestFailedException ex) when (ex.Status is 409 or 412 && attempt < MaxSummaryRetries)
            {
                // Optimistic concurrency collision — retry with fresh ETag.
            }
            catch (Exception ex)
            {
                instrumentation.SecuritySummaryUpdateFailed(flag.OrgKey, attempt, ex.Message);
                return;
            }
        }
    }
}
