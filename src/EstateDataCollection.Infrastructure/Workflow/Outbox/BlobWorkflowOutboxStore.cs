using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Workflow.Outbox;

/// <summary>
/// Azure Blob Storage implementation of <see cref="IWorkflowOutboxStore"/> storing durable outbox records under
/// <c>outbox/{entryId}.json</c> in Core Storage with ETag optimistic concurrency (ADR 0036).
/// </summary>
public sealed class BlobWorkflowOutboxStore(
    BlobServiceClient blobServiceClient,
    IOptions<BlobSubmissionRepositoryOptions> options,
    IStorageContainerEnsurer? containerEnsurer = null
) : IWorkflowOutboxStore
{
    private const string OutboxPrefix = "outbox/";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    public async Task<Result<WorkflowOutboxEntry>> EnqueueAsync(
        WorkflowOutboxEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        try
        {
            var container = await GetContainerAsync(cancellationToken);
            var blobClient = container.GetBlobClient(BuildBlobName(entry.EntryId));
            var jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry, JsonOptions));
            using var stream = new MemoryStream(jsonBytes);

            await blobClient.UploadAsync(
                stream,
                new BlobUploadOptions
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                    Metadata = BuildMetadata(entry),
                    Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }
                },
                cancellationToken);

            return entry;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    public async Task<Result<IReadOnlyList<WorkflowOutboxRecord>>> ListPendingAsync(
        DateTimeOffset asOfUtc,
        int maxItems = 100,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            if ((await container.ExistsAsync(cancellationToken))?.Value != true)
            {
                return Array.Empty<WorkflowOutboxRecord>();
            }

            var cap = Math.Clamp(maxItems, 1, 500);
            var candidateNames = new List<string>();

            await foreach (var item in container.GetBlobsAsync(
                traits: BlobTraits.Metadata,
                states: BlobStates.None,
                prefix: OutboxPrefix,
                cancellationToken: cancellationToken))
            {
                if (!item.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (item.Metadata is not null &&
                    item.Metadata.TryGetValue("outbox_status", out var rawStatus) &&
                    !string.Equals(rawStatus, nameof(WorkflowOutboxStatus.Pending), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                candidateNames.Add(item.Name);
                if (candidateNames.Count >= cap)
                {
                    break;
                }
            }

            if (candidateNames.Count == 0)
            {
                return Array.Empty<WorkflowOutboxRecord>();
            }

            var records = new ConcurrentBag<WorkflowOutboxRecord>();
            await Parallel.ForEachAsync(
                candidateNames,
                new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
                async (name, ct) =>
                {
                    try
                    {
                        var dl = await container.GetBlobClient(name).DownloadContentAsync(ct);
                        var entry = JsonSerializer.Deserialize<WorkflowOutboxEntry>(dl.Value.Content.ToString(), JsonOptions);
                        if (entry is not null &&
                            entry.Status == WorkflowOutboxStatus.Pending &&
                            entry.NextAttemptAtUtc <= asOfUtc)
                        {
                            records.Add(new WorkflowOutboxRecord(entry, dl.Value.Details?.ETag.ToString()));
                        }
                    }
                    catch (RequestFailedException ex) when (ex.Status == 404)
                    {
                        // Concurrently removed
                    }
                });

            return records
                .OrderBy(r => r.Entry.CreatedAtUtc)
                .ThenBy(r => r.Entry.EntryId)
                .ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<WorkflowOutboxRecord>> UpdateAsync(
        WorkflowOutboxEntry entry,
        string? expectedETag,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        try
        {
            var container = await GetContainerAsync(cancellationToken);
            var blobClient = container.GetBlobClient(BuildBlobName(entry.EntryId));
            var jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry, JsonOptions));
            using var stream = new MemoryStream(jsonBytes);

            var response = await blobClient.UploadAsync(
                stream,
                new BlobUploadOptions
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                    Metadata = BuildMetadata(entry),
                    Conditions = !string.IsNullOrWhiteSpace(expectedETag)
                        ? new BlobRequestConditions { IfMatch = new ETag(expectedETag) }
                        : null
                },
                cancellationToken);

            return new WorkflowOutboxRecord(entry, response?.Value?.ETag.ToString());
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            return Error.Conflict(ErrorCodes.StorageUploadFailed, new { Message = $"Outbox entry '{entry.EntryId}' was modified concurrently." });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    private Task<BlobContainerClient> GetContainerAsync(CancellationToken cancellationToken)
    {
        var name = options.Value.PayloadContainerName;
        if (containerEnsurer is not null)
        {
            return containerEnsurer.GetEnsuredContainerAsync(blobServiceClient, name, PublicAccessType.None, cancellationToken);
        }

        return EnsureFallbackAsync(name, cancellationToken);
    }

    private async Task<BlobContainerClient> EnsureFallbackAsync(string name, CancellationToken cancellationToken)
    {
        var container = blobServiceClient.GetBlobContainerClient(name);
        await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);
        return container;
    }

    private static string BuildBlobName(Guid entryId) => $"{OutboxPrefix}{entryId:D}.json";

    private static Dictionary<string, string> BuildMetadata(WorkflowOutboxEntry entry) => new(StringComparer.Ordinal)
    {
        ["outbox_status"] = entry.Status.ToString(),
        ["event_type"] = entry.EventType,
        ["attempt_count"] = entry.AttemptCount.ToString(CultureInfo.InvariantCulture)
    };
}
