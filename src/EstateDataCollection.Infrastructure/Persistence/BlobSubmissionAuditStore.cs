using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Serialization;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence;

public sealed class BlobSubmissionAuditStore(
    BlobServiceClient blobServiceClient,
    IOptions<BlobSubmissionRepositoryOptions> options,
    BlobSubmissionAuditStoreInstrumentation instrumentation,
    ISubmissionRequestCache? requestCache = null
) : ISubmissionAuditStore
{
    public async Task<Result<string>> AppendAsync(SubmissionAuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        try
        {
            var payloadContainer = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            var fileName = SubmissionBlobPathResolver.BuildAuditFileName(entry.TimestampUtc, entry.EventId);
            var prefix = ResolvePrefix(entry.SubmissionId);
            var blobName = $"{prefix}{fileName}";
            var blobClient = payloadContainer.GetBlobClient(blobName);

            var jsonBytes = Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(entry, CamelCasePersistenceJsonSerializerContext.Default.SubmissionAuditEntry));
            using var stream = new MemoryStream(jsonBytes);

            var metadata = new Dictionary<string, string>
            {
                ["submission_id"] = entry.SubmissionId.ToString(),
                ["event_id"] = entry.EventId.ToString(),
                ["action"] = entry.Action,
                ["outcome_status"] = entry.Outcome.Status.ToString(),
                ["http_status"] = entry.Outcome.HttpStatus.ToString(),
                ["timestamp_utc"] = entry.TimestampUtc.ToUniversalTime().ToString("O")
            };

            if (!string.IsNullOrWhiteSpace(entry.SchemaName))
            {
                metadata["schema_name"] = entry.SchemaName;
            }

            if (entry.SchemaVersion.HasValue)
            {
                metadata["schema_version"] = entry.SchemaVersion.Value.ToString();
            }

            var uploadOptions = new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                Metadata = metadata,
                Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }
            };

            await blobClient.UploadAsync(stream, uploadOptions, cancellationToken);

            // Mirror post-promotion audit entries (e.g. FinaliseSubmission Succeeded written after PromoteToProcessedAsync returns)
            await TryMirrorToProcessedBundleAsync(
                payloadContainer,
                entry.SubmissionId,
                fileName,
                jsonBytes,
                metadata,
                cancellationToken);

            instrumentation.AuditEntryAppended(
                entry.SubmissionId,
                entry.EventId,
                entry.Action,
                entry.Outcome.Status.ToString(),
                blobName);

            return blobName;
        }
        catch (Exception ex)
        {
            instrumentation.AuditAppendFailed(entry.SubmissionId, entry.EventId, ex.Message);
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    public async Task<Result<IReadOnlyList<SubmissionAuditEntry>>> ListAsync(
        Guid submissionId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            if (!(await container.ExistsAsync(cancellationToken)).Value)
            {
                return Array.Empty<SubmissionAuditEntry>();
            }

            var prefix = ResolvePrefix(submissionId);
            var blobNames = new List<string>();

            await foreach (var blobItem in container.GetBlobsAsync(traits: BlobTraits.None, states: BlobStates.None, prefix: prefix, cancellationToken: cancellationToken))
            {
                if (blobItem.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    blobNames.Add(blobItem.Name);
                }
            }

            if (blobNames.Count == 0)
            {
                return Array.Empty<SubmissionAuditEntry>();
            }

            var entries = new ConcurrentBag<SubmissionAuditEntry>();
            await Parallel.ForEachAsync(
                blobNames,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = 8,
                    CancellationToken = cancellationToken
                },
                async (name, ct) =>
                {
                    var blobClient = container.GetBlobClient(name);
                    var download = await blobClient.DownloadContentAsync(ct);
                    var entry = JsonSerializer.Deserialize(
                        download.Value.Content.ToString(),
                        CamelCasePersistenceJsonSerializerContext.Default.SubmissionAuditEntry);
                    if (entry is not null)
                    {
                        entries.Add(entry);
                    }
                });

            var ordered = entries
                .OrderBy(e => e.TimestampUtc)
                .ThenBy(e => e.EventId)
                .ToList();

            return ordered;
        }
        catch (Exception ex)
        {
            instrumentation.AuditListFailed(submissionId, ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    private async Task TryMirrorToProcessedBundleAsync(
        BlobContainerClient payloadContainer,
        Guid submissionId,
        string fileName,
        byte[] jsonBytes,
        Dictionary<string, string> metadata,
        CancellationToken cancellationToken)
    {
        string? processedBundlePrefix = null;

        // Fast-path: reuse the SubmissionSession from explicit scoped ISubmissionRequestCache (or ExecutionScope fallback)
        // to avoid 2 redundant Blob round-trips (Exists + Download) on every draft PUT / status / file init audit write.
        if (requestCache is not null && requestCache.TryGetSession(submissionId, out var reqCachedSession))
        {
            if (!reqCachedSession.IsFinalised)
            {
                return;
            }

            processedBundlePrefix = reqCachedSession.ProcessedBundlePrefix;
        }
        else if (ExecutionScope.Current is { } scope &&
            scope.TryGetExtension<SubmissionSession>(out var cachedSession) &&
            cachedSession.SubmissionId == submissionId)
        {
            if (!cachedSession.IsFinalised)
            {
                return;
            }

            processedBundlePrefix = cachedSession.ProcessedBundlePrefix;
        }

        if (string.IsNullOrWhiteSpace(processedBundlePrefix))
        {
            var sessionBlobName = options.Value.SessionBlobNameFormat.FormatWith(new { submissionId });
            var sessionBlob = payloadContainer.GetBlobClient(sessionBlobName);
            if (sessionBlob is null)
            {
                return;
            }

            var existsResponse = await sessionBlob.ExistsAsync(cancellationToken);
            if (existsResponse?.Value != true)
            {
                return;
            }

            var sessionDownload = await sessionBlob.DownloadContentAsync(cancellationToken);
            if (sessionDownload?.Value is null)
            {
                return;
            }

            var session = JsonSerializer.Deserialize<SubmissionSession>(sessionDownload.Value.Content.ToString());
            if (session is null || string.IsNullOrWhiteSpace(session.ProcessedBundlePrefix))
            {
                return;
            }

            processedBundlePrefix = session.ProcessedBundlePrefix;
        }

        var processedContainer = blobServiceClient.GetBlobContainerClient(options.Value.ProcessedContainerName);
        if (processedContainer is null)
        {
            return;
        }

        var mirrorBlobName = SubmissionBlobPathResolver.BuildProcessedAuditBlobName(processedBundlePrefix, fileName);
        var mirrorBlob = processedContainer.GetBlobClient(mirrorBlobName);
        if (mirrorBlob is null)
        {
            return;
        }

        using var mirrorStream = new MemoryStream(jsonBytes);
        var mirrorUploadOptions = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
            Metadata = new Dictionary<string, string>(metadata),
            Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }
        };

        try
        {
            await mirrorBlob.UploadAsync(mirrorStream, mirrorUploadOptions, cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 409)
        {
            // Already mirrored (idempotent)
        }
    }

    private string ResolvePrefix(Guid submissionId)
    {
        return SubmissionBlobPathResolver.ResolveAuditPrefix(options.Value.AuditBlobPrefixFormat, submissionId);
    }
}
