using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Workflow.Bookmarks;

/// <summary>
/// Azure Blob Storage implementation of <see cref="IWorkflowBookmarkStore"/> (ADR 0031).
/// Persists lightweight routing and support-forensics bookmarks under
/// <c>{WorkflowBookmarksContainerName}/{pipelineName}/{correlationKey}.json</c> with ETag optimistic
/// concurrency and blob metadata tags for O(1) diagnostic filtering.
/// </summary>
public sealed class BlobWorkflowBookmarkStore(
    BlobServiceClient blobServiceClient,
    IOptions<BlobSubmissionRepositoryOptions> options,
    BlobWorkflowBookmarkStoreInstrumentation instrumentation
) : IWorkflowBookmarkStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    public async Task<Result<WorkflowBookmarkRecord>> SaveAsync(
        WorkflowSuspensionBookmark bookmark,
        string? expectedETag = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bookmark);

        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.WorkflowBookmarksContainerName);
            await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);

            var blobName = SubmissionBlobPathResolver.BuildWorkflowBookmarkBlobName(
                bookmark.PipelineName,
                bookmark.CorrelationKey);
            var blobClient = container.GetBlobClient(blobName);

            var jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(bookmark, JsonOptions));
            using var stream = new MemoryStream(jsonBytes);

            var metadata = BuildMetadata(bookmark);
            var conditions = string.IsNullOrWhiteSpace(expectedETag)
                ? new BlobRequestConditions { IfNoneMatch = ETag.All }
                : new BlobRequestConditions { IfMatch = new ETag(expectedETag) };

            var uploadOptions = new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                Metadata = metadata,
                Conditions = conditions
            };

            var response = await blobClient.UploadAsync(stream, uploadOptions, cancellationToken);
            var savedETag = response?.Value?.ETag.ToString();

            instrumentation.BookmarkSaved(
                bookmark.PipelineName,
                bookmark.CorrelationKey,
                bookmark.Status.ToString(),
                bookmark.OriginExecutionId,
                bookmark.OriginTraceId ?? "none",
                blobName);

            return new WorkflowBookmarkRecord(bookmark, savedETag);
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            instrumentation.BookmarkConcurrencyConflict(bookmark.PipelineName, bookmark.CorrelationKey, ex.Message);
            return Error.Conflict(
                ErrorCodes.WorkflowBookmarkConflict,
                new { Message = WorkflowMessages.BookmarkConflict(bookmark.PipelineName, bookmark.CorrelationKey) });
        }
        catch (Exception ex)
        {
            instrumentation.BookmarkSaveFailed(bookmark.PipelineName, bookmark.CorrelationKey, ex.Message);
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    public async Task<Result<WorkflowBookmarkRecord?>> GetAsync(
        string pipelineName,
        string correlationKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pipelineName) || string.IsNullOrWhiteSpace(correlationKey))
        {
            return (WorkflowBookmarkRecord?)null;
        }

        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.WorkflowBookmarksContainerName);
            var blobName = SubmissionBlobPathResolver.BuildWorkflowBookmarkBlobName(pipelineName, correlationKey);
            var blobClient = container.GetBlobClient(blobName);

            var download = await blobClient.DownloadContentAsync(cancellationToken);
            if (download?.Value is null)
            {
                return (WorkflowBookmarkRecord?)null;
            }

            var bookmark = JsonSerializer.Deserialize<WorkflowSuspensionBookmark>(
                download.Value.Content.ToString(),
                JsonOptions);

            if (bookmark is null)
            {
                return (WorkflowBookmarkRecord?)null;
            }

            return new WorkflowBookmarkRecord(bookmark, download.Value.Details?.ETag.ToString());
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return (WorkflowBookmarkRecord?)null;
        }
        catch (Exception ex)
        {
            instrumentation.BookmarkReadFailed(pipelineName, correlationKey, ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<IReadOnlyList<WorkflowSuspensionBookmark>>> ListAsync(
        string? pipelineName = null,
        WorkflowBookmarkStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.WorkflowBookmarksContainerName);
            var exists = await container.ExistsAsync(cancellationToken);
            if (exists?.Value != true)
            {
                return Array.Empty<WorkflowSuspensionBookmark>();
            }

            var prefix = SubmissionBlobPathResolver.ResolveWorkflowBookmarkPrefix(pipelineName);
            var statusFilter = status?.ToString();
            var results = new List<WorkflowSuspensionBookmark>();

            await foreach (var blobItem in container.GetBlobsAsync(
                traits: BlobTraits.Metadata,
                states: BlobStates.None,
                prefix: prefix,
                cancellationToken: cancellationToken))
            {
                if (!blobItem.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (statusFilter is not null &&
                    blobItem.Metadata is not null &&
                    blobItem.Metadata.TryGetValue("bookmark_status", out var metaStatus) &&
                    !string.Equals(metaStatus, statusFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var blobClient = container.GetBlobClient(blobItem.Name);
                var download = await blobClient.DownloadContentAsync(cancellationToken);
                if (download?.Value is null)
                {
                    continue;
                }

                var bookmark = JsonSerializer.Deserialize<WorkflowSuspensionBookmark>(
                    download.Value.Content.ToString(),
                    JsonOptions);
                if (bookmark is null)
                {
                    continue;
                }

                if (status.HasValue && bookmark.Status != status.Value)
                {
                    continue;
                }

                results.Add(bookmark);
            }

            return results
                .OrderByDescending(b => b.SuspendedAtUtc)
                .ThenBy(b => b.CorrelationKey, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            instrumentation.BookmarkListFailed(pipelineName ?? "all", ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    private static Dictionary<string, string> BuildMetadata(WorkflowSuspensionBookmark bookmark)
    {
        var metadata = new Dictionary<string, string>
        {
            ["bookmark_status"] = bookmark.Status.ToString(),
            ["pipeline_name"] = bookmark.PipelineName,
            ["waiting_for_event"] = bookmark.WaitingForEvent,
            ["origin_execution_id"] = bookmark.OriginExecutionId.ToString(),
            ["suspended_at_utc"] = bookmark.SuspendedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
        };

        if (!string.IsNullOrWhiteSpace(bookmark.OriginTraceId))
        {
            metadata["origin_trace_id"] = bookmark.OriginTraceId;
        }

        if (!string.IsNullOrWhiteSpace(bookmark.ResumedTraceId))
        {
            metadata["resumed_trace_id"] = bookmark.ResumedTraceId;
        }

        if (bookmark.ExpiresAtUtc.HasValue)
        {
            metadata["expires_at_utc"] = bookmark.ExpiresAtUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        }

        return metadata;
    }
}
