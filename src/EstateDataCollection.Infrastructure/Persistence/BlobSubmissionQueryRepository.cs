using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence;

public sealed class BlobSubmissionQueryRepository(
    BlobServiceClient blobServiceClient,
    IOptions<BlobSubmissionRepositoryOptions> options,
    BlobSubmissionQueryRepositoryInstrumentation instrumentation,
    ISubmissionReadIndex? readIndex = null
) : ISubmissionQueryRepository
{
    private sealed class SubmissionAccumulator
    {
        public string? SessionBlobName { get; set; }
        public IDictionary<string, string>? SessionMetadata { get; set; }
        public bool HasDraftJson { get; set; }
        public int DraftChunkCount { get; set; }
        public DateTimeOffset? LastDraftAtUtc { get; set; }
        public int AuditCount { get; set; }
        public string? LatestAuditBlobName { get; set; }
        public IDictionary<string, string>? LatestAuditMetadata { get; set; }
        public DateTimeOffset? LatestAuditAtUtc { get; set; }
        public int FileCount { get; set; }
        public int UnsafeOrFailedFileCount { get; set; }
        public long TotalFileBytes { get; set; }
    }

    public async Task<Result<SubmissionSummaryPage>> ListSubmissionsPageAsync(
        SubmissionQueryPageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (readIndex is { IsEnabled: true })
        {
            return await readIndex.QueryPageAsync(request, cancellationToken);
        }

        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 500);

        var allResult = await ListSubmissionsAsync(
            request.SchemaName,
            request.SchemaVersion,
            request.Status,
            request.SearchQuery,
            cancellationToken,
            request.OwnerOrgKey);

        if (allResult.IsFailure)
        {
            return allResult.Error;
        }

        var all = allResult.Value;
        var skip = (page - 1) * pageSize;
        var items = skip < all.Count
            ? all.Skip(skip).Take(pageSize).ToArray()
            : Array.Empty<SubmissionSummary>();

        return new SubmissionSummaryPage(
            Items: items,
            TotalCount: all.Count,
            Page: page,
            PageSize: pageSize,
            HasMore: skip + items.Length < all.Count);
    }

    public async Task<Result<IReadOnlyList<SubmissionSummary>>> ListSubmissionsAsync(
        string? schemaName = null,
        int? schemaVersion = null,
        SubmissionStatusFilter? status = null,
        string? searchQuery = null,
        CancellationToken cancellationToken = default,
        string? ownerOrgKey = null)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            if (!(await container.ExistsAsync(cancellationToken)).Value)
            {
                return Array.Empty<SubmissionSummary>();
            }

            var accumulators = new Dictionary<Guid, SubmissionAccumulator>();

            await foreach (var blobItem in container.GetBlobsAsync(
                               traits: BlobTraits.Metadata,
                               states: BlobStates.None,
                               prefix: null,
                               cancellationToken: cancellationToken))
            {
                var slashIndex = blobItem.Name.IndexOf('/');
                if (slashIndex <= 0)
                {
                    continue;
                }

                var prefixSegment = blobItem.Name[..slashIndex];
                if (!Guid.TryParse(prefixSegment, out var submissionId))
                {
                    continue;
                }

                if (!accumulators.TryGetValue(submissionId, out var acc))
                {
                    acc = new SubmissionAccumulator();
                    accumulators[submissionId] = acc;
                }

                var relative = blobItem.Name[(slashIndex + 1)..];
                if (string.Equals(relative, "session.json", StringComparison.OrdinalIgnoreCase))
                {
                    acc.SessionBlobName = blobItem.Name;
                    acc.SessionMetadata = blobItem.Metadata;
                }
                else if (string.Equals(relative, "draft.json", StringComparison.OrdinalIgnoreCase))
                {
                    acc.HasDraftJson = true;
                    var draftTs = SubmissionBlobPathResolver.TryReadTimestampFromMetadata(blobItem.Metadata, "last_saved_at_utc")
                                  ?? blobItem.Properties.LastModified
                                  ?? blobItem.Properties.CreatedOn;
                    if (draftTs.HasValue && (!acc.LastDraftAtUtc.HasValue || draftTs > acc.LastDraftAtUtc))
                    {
                        acc.LastDraftAtUtc = draftTs;
                    }
                }
                else if (relative.StartsWith("drafts/", StringComparison.OrdinalIgnoreCase) &&
                         relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    acc.DraftChunkCount++;
                    var chunkTs = SubmissionBlobPathResolver.TryReadTimestampFromMetadata(blobItem.Metadata, "created_at_utc")
                                  ?? blobItem.Properties.CreatedOn
                                  ?? blobItem.Properties.LastModified;
                    if (chunkTs.HasValue && (!acc.LastDraftAtUtc.HasValue || chunkTs > acc.LastDraftAtUtc))
                    {
                        acc.LastDraftAtUtc = chunkTs;
                    }
                }
                else if (relative.StartsWith("audit/", StringComparison.OrdinalIgnoreCase) &&
                         relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    acc.AuditCount++;
                    var auditTs = SubmissionBlobPathResolver.TryReadTimestampFromMetadata(blobItem.Metadata, "timestamp_utc")
                                  ?? blobItem.Properties.CreatedOn
                                  ?? blobItem.Properties.LastModified;

                    if (acc.LatestAuditBlobName is null ||
                        string.Compare(blobItem.Name, acc.LatestAuditBlobName, StringComparison.Ordinal) > 0)
                    {
                        acc.LatestAuditBlobName = blobItem.Name;
                        acc.LatestAuditMetadata = blobItem.Metadata;
                        acc.LatestAuditAtUtc = auditTs;
                    }
                }
                else if (relative.StartsWith("files/meta/", StringComparison.OrdinalIgnoreCase) &&
                         relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    // O(1) attachment & security badge rollup directly from stamped blob metadata (ignoring files/content/*).
                    acc.FileCount++;
                    if (blobItem.Metadata is not null)
                    {
                        if (blobItem.Metadata.TryGetValue("file_status", out var rawStatus) &&
                            Enum.TryParse<SubmissionFileStatus>(rawStatus, ignoreCase: true, out var fileStatus) &&
                            fileStatus is SubmissionFileStatus.Unsafe or SubmissionFileStatus.ScanFailed)
                        {
                            acc.UnsafeOrFailedFileCount++;
                        }

                        if (blobItem.Metadata.TryGetValue("file_size_bytes", out var rawBytes) &&
                            long.TryParse(rawBytes, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedBytes) &&
                            parsedBytes > 0)
                        {
                            acc.TotalFileBytes += parsedBytes;
                        }
                    }
                }
            }

            var candidateSessions = accumulators
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Value.SessionBlobName))
                .Where(kv => MatchesMetadataSchemaFilter(kv.Value.SessionMetadata, schemaName, schemaVersion))
                .ToList();

            var summaries = new ConcurrentBag<SubmissionSummary>();
            var fallbackDownloads = new List<KeyValuePair<Guid, SubmissionAccumulator>>();

            // Fast-path: build summaries directly from stamped v2 session.json blob metadata (0 blob downloads).
            foreach (var candidate in candidateSessions)
            {
                if (TryBuildSummaryFromMetadata(
                        candidate.Key,
                        candidate.Value,
                        schemaName,
                        schemaVersion,
                        status,
                        ownerOrgKey,
                        searchQuery,
                        out var fastSummary,
                        out var filteredOut))
                {
                    if (!filteredOut && fastSummary is not null)
                    {
                        summaries.Add(fastSummary);
                    }
                }
                else
                {
                    fallbackDownloads.Add(candidate);
                }
            }

            // Legacy fallback: download session.json concurrently in bounded parallelism (replaces serial N+1 loop).
            if (fallbackDownloads.Count > 0)
            {
                await Parallel.ForEachAsync(
                    fallbackDownloads,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = 8,
                        CancellationToken = cancellationToken
                    },
                    async (pair, ct) =>
                    {
                        var (submissionId, acc) = pair;
                        var sessionBlob = container.GetBlobClient(acc.SessionBlobName!);
                        var download = await sessionBlob.DownloadContentAsync(ct);
                        var session = JsonSerializer.Deserialize<SubmissionSession>(download.Value.Content.ToString());
                        if (session is null)
                        {
                            return;
                        }

                        var summary = BuildSummaryIfMatches(
                            submissionId: submissionId,
                            sessionSchemaName: session.SchemaName,
                            effectiveSchemaVersion: session.EffectiveSchemaVersion,
                            createdAtUtc: session.CreatedAtUtc,
                            finalisedAtUtc: session.FinalisedAtUtc,
                            isFinalised: session.IsFinalised,
                            identifierType: session.IdentifierType,
                            identifierValue: session.IdentifierValue,
                            sessionOwnerOrgKey: session.OwnerOrgKey,
                            acc: acc,
                            schemaNameFilter: schemaName,
                            schemaVersionFilter: schemaVersion,
                            statusFilter: status,
                            ownerOrgFilter: ownerOrgKey,
                            searchQuery: searchQuery);

                        if (summary is not null)
                        {
                            summaries.Add(summary);
                        }
                    });
            }

            return summaries
                .OrderByDescending(s => s.LastActivityAtUtc)
                .ThenByDescending(s => s.SubmissionId)
                .ToList();
        }
        catch (Exception ex)
        {
            instrumentation.QueryListFailed(ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<SubmissionProcessedArtifact?>> GetProcessedArtefactAsync(
        SubmissionSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        try
        {
            var processedContainer = blobServiceClient.GetBlobContainerClient(options.Value.ProcessedContainerName);
            if (!(await processedContainer.ExistsAsync(cancellationToken)).Value)
            {
                return (SubmissionProcessedArtifact?)null;
            }

            if (!string.IsNullOrWhiteSpace(session.ProcessedBundlePrefix))
            {
                var bundlePayloadName = SubmissionBlobPathResolver.BuildProcessedPayloadBlobName(session.ProcessedBundlePrefix);
                var bundleBlob = processedContainer.GetBlobClient(bundlePayloadName);
                if ((await bundleBlob.ExistsAsync(cancellationToken)).Value)
                {
                    return await ReadProcessedArtefactAsync(bundleBlob, cancellationToken);
                }
            }

            var expectedName = SubmissionBlobPathResolver.ResolveProcessedBlobName(
                options.Value.ProcessedBlobNameFormat,
                session.IdentifierType,
                session.IdentifierValue,
                session.SchemaName,
                session.EffectiveSchemaVersion,
                session.SubmissionId);

            var directBlob = processedContainer.GetBlobClient(expectedName);
            if ((await directBlob.ExistsAsync(cancellationToken)).Value)
            {
                return await ReadProcessedArtefactAsync(directBlob, cancellationToken);
            }

            var bundleSuffix = $"/{session.SubmissionId}/payload.json";
            var legacySuffix = $"/{session.SubmissionId}.json";
            await foreach (var blobItem in processedContainer.GetBlobsAsync(cancellationToken: cancellationToken))
            {
                if (blobItem.Name.EndsWith(bundleSuffix, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(blobItem.Name, $"{session.SubmissionId}/payload.json", StringComparison.OrdinalIgnoreCase) ||
                    blobItem.Name.EndsWith(legacySuffix, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(blobItem.Name, $"{session.SubmissionId}.json", StringComparison.OrdinalIgnoreCase))
                {
                    var matchBlob = processedContainer.GetBlobClient(blobItem.Name);
                    return await ReadProcessedArtefactAsync(matchBlob, cancellationToken);
                }
            }

            return (SubmissionProcessedArtifact?)null;
        }
        catch (Exception ex)
        {
            instrumentation.ProcessedLookupFailed(session.SubmissionId, ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    private static async Task<SubmissionProcessedArtifact> ReadProcessedArtefactAsync(
        BlobClient blobClient,
        CancellationToken cancellationToken)
    {
        // Single round-trip: DownloadContentAsync already returns Details.Metadata, ContentLength, and LastModified.
        var download = await blobClient.DownloadContentAsync(cancellationToken);
        var content = download.Value.Content.ToString();
        var details = download.Value.Details;
        var metadata = details?.Metadata;

        string? sha256 = null;
        var status = ProcessedArtifactStatus.ReadyForCde;
        DateTimeOffset? finalisedAtUtc = null;

        if (metadata is not null)
        {
            metadata.TryGetValue("payload_sha256", out sha256);
            if (metadata.TryGetValue("status", out var rawStatus) &&
                Enum.TryParse<ProcessedArtifactStatus>(rawStatus, ignoreCase: true, out var parsedStatus))
            {
                status = parsedStatus;
            }
            finalisedAtUtc = SubmissionBlobPathResolver.TryReadTimestampFromMetadata(metadata, "finalized_at_utc");
        }

        sha256 ??= Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        var sizeBytes = details is { ContentLength: > 0 }
            ? details.ContentLength
            : Encoding.UTF8.GetByteCount(content);
        var lastModified = details?.LastModified ?? DateTimeOffset.UtcNow;

        return new SubmissionProcessedArtifact(
            BlobName: blobClient.Name,
            BlobUri: blobClient.Uri.AbsolutePath,
            PayloadJson: content,
            Sha256Hash: sha256,
            SizeBytes: sizeBytes,
            FinalisedAtUtc: finalisedAtUtc ?? lastModified,
            Status: status);
    }

    private static bool TryBuildSummaryFromMetadata(
        Guid submissionId,
        SubmissionAccumulator acc,
        string? schemaNameFilter,
        int? schemaVersionFilter,
        SubmissionStatusFilter? statusFilter,
        string? ownerOrgFilter,
        string? searchQuery,
        out SubmissionSummary? summary,
        out bool filteredOut)
    {
        summary = null;
        filteredOut = false;

        var meta = acc.SessionMetadata;
        if (meta is null ||
            !meta.TryGetValue("meta_v", out var metaVer) ||
            !string.Equals(metaVer, "2", StringComparison.Ordinal) ||
            !meta.TryGetValue("schema_name", out var rawSchemaName) ||
            string.IsNullOrWhiteSpace(rawSchemaName) ||
            !meta.TryGetValue("schema_version", out var rawVersion) ||
            !int.TryParse(rawVersion, NumberStyles.Integer, CultureInfo.InvariantCulture, out var effectiveVersion) ||
            !meta.TryGetValue("is_finalised", out var rawFinalised) ||
            !bool.TryParse(rawFinalised, out var isFinalised))
        {
            return false;
        }

        var createdAt = SubmissionBlobPathResolver.TryReadTimestampFromMetadata(meta, "created_at_utc");
        if (!createdAt.HasValue)
        {
            return false;
        }

        var finalisedAt = SubmissionBlobPathResolver.TryReadTimestampFromMetadata(meta, "finalised_at_utc");
        var ownerOrg = meta.TryGetValue("owner_org_key", out var rawOrg) && !string.IsNullOrWhiteSpace(rawOrg)
            ? UnescapeMetadataValue(rawOrg)
            : null;
        var idType = meta.TryGetValue("identifier_type", out var rawIdType) && !string.IsNullOrWhiteSpace(rawIdType)
            ? UnescapeMetadataValue(rawIdType)
            : null;
        var idValue = meta.TryGetValue("identifier_value", out var rawIdVal) && !string.IsNullOrWhiteSpace(rawIdVal)
            ? UnescapeMetadataValue(rawIdVal)
            : null;

        summary = BuildSummaryIfMatches(
            submissionId: submissionId,
            sessionSchemaName: UnescapeMetadataValue(rawSchemaName),
            effectiveSchemaVersion: effectiveVersion,
            createdAtUtc: createdAt.Value,
            finalisedAtUtc: finalisedAt,
            isFinalised: isFinalised,
            identifierType: idType,
            identifierValue: idValue,
            sessionOwnerOrgKey: ownerOrg,
            acc: acc,
            schemaNameFilter: schemaNameFilter,
            schemaVersionFilter: schemaVersionFilter,
            statusFilter: statusFilter,
            ownerOrgFilter: ownerOrgFilter,
            searchQuery: searchQuery);

        filteredOut = summary is null;
        return true;
    }

    private static string UnescapeMetadataValue(string value)
    {
        return value.Contains('%', StringComparison.Ordinal)
            ? Uri.UnescapeDataString(value)
            : value;
    }

    private static SubmissionSummary? BuildSummaryIfMatches(
        Guid submissionId,
        string sessionSchemaName,
        int effectiveSchemaVersion,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? finalisedAtUtc,
        bool isFinalised,
        string? identifierType,
        string? identifierValue,
        string? sessionOwnerOrgKey,
        SubmissionAccumulator acc,
        string? schemaNameFilter,
        int? schemaVersionFilter,
        SubmissionStatusFilter? statusFilter,
        string? ownerOrgFilter,
        string? searchQuery)
    {
        if (!string.IsNullOrWhiteSpace(schemaNameFilter) &&
            !string.Equals(sessionSchemaName, schemaNameFilter.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (schemaVersionFilter.HasValue && effectiveSchemaVersion != schemaVersionFilter.Value)
        {
            return null;
        }

        var effectiveDraftCount = acc.DraftChunkCount > 0
            ? acc.DraftChunkCount
            : acc.HasDraftJson ? 1 : 0;

        var hasDraftPayload = !isFinalised && (acc.HasDraftJson || acc.DraftChunkCount > 0);
        var lifecycleState = isFinalised
            ? SubmissionLifecycleState.Finalised
            : hasDraftPayload
                ? SubmissionLifecycleState.Draft
                : SubmissionLifecycleState.AwaitingPayload;

        string? lastAuditAction = null;
        SubmissionAuditOutcomeStatus? lastAuditOutcome = null;
        int? lastAuditHttp = null;

        if (acc.LatestAuditMetadata is not null)
        {
            acc.LatestAuditMetadata.TryGetValue("action", out lastAuditAction);
            if (acc.LatestAuditMetadata.TryGetValue("outcome_status", out var rawOutcome) &&
                Enum.TryParse<SubmissionAuditOutcomeStatus>(rawOutcome, ignoreCase: true, out var parsedOutcome))
            {
                lastAuditOutcome = parsedOutcome;
            }
            if (acc.LatestAuditMetadata.TryGetValue("http_status", out var rawHttp) &&
                int.TryParse(rawHttp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedHttp))
            {
                lastAuditHttp = parsedHttp;
            }
        }

        var lastActivity = MaxTimestamp(
            createdAtUtc,
            finalisedAtUtc,
            acc.LastDraftAtUtc,
            acc.LatestAuditAtUtc);

        var summary = new SubmissionSummary(
            SubmissionId: submissionId,
            SchemaName: sessionSchemaName,
            SchemaVersion: effectiveSchemaVersion,
            CreatedAtUtc: createdAtUtc,
            FinalisedAtUtc: finalisedAtUtc,
            LastActivityAtUtc: lastActivity,
            IsFinalised: isFinalised,
            LifecycleState: lifecycleState,
            IdentifierType: identifierType,
            IdentifierValue: identifierValue,
            HasDraftPayload: hasDraftPayload,
            DraftCount: effectiveDraftCount,
            LastDraftAtUtc: acc.LastDraftAtUtc,
            AuditEventCount: acc.AuditCount,
            LastAuditAction: lastAuditAction,
            LastAuditOutcome: lastAuditOutcome,
            LastAuditHttpStatus: lastAuditHttp,
            LastAuditAtUtc: acc.LatestAuditAtUtc,
            FileCount: acc.FileCount,
            UnsafeOrFailedFileCount: acc.UnsafeOrFailedFileCount,
            TotalFileBytes: acc.TotalFileBytes,
            OwnerOrgKey: sessionOwnerOrgKey);

        if (!MatchesStatusFilter(summary, statusFilter) ||
            !MatchesOwnerOrgFilter(summary, ownerOrgFilter) ||
            !MatchesSearchQuery(summary, searchQuery))
        {
            return null;
        }

        return summary;
    }

    private static bool MatchesMetadataSchemaFilter(
        IDictionary<string, string>? metadata,
        string? schemaName,
        int? schemaVersion)
    {
        if (metadata is null)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(schemaName) &&
            metadata.TryGetValue("schema_name", out var metaSchema) &&
            !string.Equals(UnescapeMetadataValue(metaSchema), schemaName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (schemaVersion.HasValue &&
            metadata.TryGetValue("schema_version", out var metaVersion) &&
            int.TryParse(metaVersion, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedVersion) &&
            parsedVersion != schemaVersion.Value)
        {
            return false;
        }

        return true;
    }

    private static bool MatchesStatusFilter(SubmissionSummary summary, SubmissionStatusFilter? status)
    {
        return status switch
        {
            null or SubmissionStatusFilter.All => true,
            SubmissionStatusFilter.Finalised => summary.IsFinalised,
            SubmissionStatusFilter.Draft => !summary.IsFinalised,
            SubmissionStatusFilter.DraftWithPayload => !summary.IsFinalised && summary.HasDraftPayload,
            SubmissionStatusFilter.AwaitingPayload => !summary.IsFinalised && !summary.HasDraftPayload,
            _ => false
        };
    }

    private static bool MatchesOwnerOrgFilter(SubmissionSummary summary, string? ownerOrgKey)
    {
        if (string.IsNullOrWhiteSpace(ownerOrgKey))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(summary.OwnerOrgKey) &&
               string.Equals(summary.OwnerOrgKey.Trim(), ownerOrgKey.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesSearchQuery(SubmissionSummary summary, string? searchQuery)
    {
        if (string.IsNullOrWhiteSpace(searchQuery))
        {
            return true;
        }

        var term = searchQuery.Trim();
        return summary.SubmissionId.ToString().Contains(term, StringComparison.OrdinalIgnoreCase) ||
               summary.SchemaName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
               (summary.IdentifierValue?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (summary.IdentifierType?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (summary.OwnerOrgKey?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (summary.LastAuditOutcome?.ToString().Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (summary.LastAuditAction?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private static DateTimeOffset MaxTimestamp(
        DateTimeOffset createdAt,
        DateTimeOffset? finalisedAt,
        DateTimeOffset? lastDraftAt,
        DateTimeOffset? lastAuditAt)
    {
        var max = createdAt;
        if (finalisedAt.HasValue && finalisedAt.Value > max)
        {
            max = finalisedAt.Value;
        }

        if (lastDraftAt.HasValue && lastDraftAt.Value > max)
        {
            max = lastDraftAt.Value;
        }

        if (lastAuditAt.HasValue && lastAuditAt.Value > max)
        {
            max = lastAuditAt.Value;
        }

        return max;
    }
}
