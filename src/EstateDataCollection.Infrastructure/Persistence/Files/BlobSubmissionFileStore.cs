using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Infrastructure.Serialization;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence.Files;

/// <summary>
/// Core Storage implementation of <see cref="ISubmissionFileStore"/> (ADR 0023, ADR 0033).
/// Stores permanent file envelopes in <c>payloads/{submissionId}/files/meta/{fileId}.json</c> with
/// <c>file_status</c> and <c>file_size_bytes</c> blob metadata and ETag optimistic concurrency,
/// reads clean draft binaries from <c>payloads/{submissionId}/files/content/{fileId}</c>,
/// and reads finalised manifests from <c>processed/{bundlePrefix}manifest.json</c>.
/// </summary>
public sealed class BlobSubmissionFileStore(
    BlobServiceClient blobServiceClient,
    IOptions<BlobSubmissionRepositoryOptions> options,
    BlobSubmissionFileStoreInstrumentation instrumentation,
    ISubmissionRequestCache? requestCache = null,
    IStorageContainerEnsurer? containerEnsurer = null
) : ISubmissionFileStore
{
    public const string FileStatusMetadataKey = "file_status";
    public const string FileSizeBytesMetadataKey = "file_size_bytes";

    private readonly ConcurrentDictionary<string, bool> _ensuredContainers = new(StringComparer.Ordinal);

    private sealed record ScopedEnvelopeListCache(Guid SubmissionId, IReadOnlyList<SubmissionFileRecord> Records);

    private static readonly JsonSerializerOptions EnvelopeJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    public async Task<Result<SubmissionFileRecord>> SaveEnvelopeAsync(
        SubmissionFileEnvelope envelope,
        string? expectedETag = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        try
        {
            var containerName = options.Value.PayloadContainerName;
            var container = containerEnsurer is not null
                ? await containerEnsurer.GetEnsuredContainerAsync(blobServiceClient, containerName, PublicAccessType.None, cancellationToken)
                : await EnsureContainerFallbackAsync(containerName, cancellationToken);

            var blobName = SubmissionBlobPathResolver.BuildSubmissionFileMetaBlobName(
                envelope.SubmissionId,
                envelope.FileId);
            var blobClient = container.GetBlobClient(blobName);

            var jsonBytes = Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(envelope, EnvelopeJsonOptions));
            using var stream = new MemoryStream(jsonBytes);

            var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [FileStatusMetadataKey] = envelope.Status.ToString(),
                [FileSizeBytesMetadataKey] = envelope.EffectiveSizeBytes.ToString(CultureInfo.InvariantCulture)
            };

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

            requestCache?.ClearFileEnvelopes(envelope.SubmissionId);
            ExecutionScope.Current?.RemoveExtension<ScopedEnvelopeListCache>();

            instrumentation.EnvelopeSaved(
                envelope.SubmissionId,
                envelope.FileId,
                envelope.Status.ToString(),
                envelope.EffectiveSizeBytes,
                blobName);

            return new SubmissionFileRecord(envelope, savedETag);
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            instrumentation.EnvelopeConcurrencyConflict(envelope.SubmissionId, envelope.FileId, ex.Message);
            return Error.Conflict(
                ErrorCodes.StorageUploadFailed,
                new { Message = $"File envelope '{envelope.FileId}' was modified concurrently." });
        }
        catch (Exception ex)
        {
            instrumentation.EnvelopeSaveFailed(envelope.SubmissionId, envelope.FileId, ex.Message);
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    public async Task<Result<SubmissionFileRecord?>> GetEnvelopeAsync(
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            var blobName = SubmissionBlobPathResolver.BuildSubmissionFileMetaBlobName(submissionId, fileId);
            var blobClient = container.GetBlobClient(blobName);

            var download = await blobClient.DownloadContentAsync(cancellationToken);
            if (download?.Value is null)
            {
                return (SubmissionFileRecord?)null;
            }

            var envelope = JsonSerializer.Deserialize<SubmissionFileEnvelope>(
                download.Value.Content.ToString(),
                EnvelopeJsonOptions);

            if (envelope is null)
            {
                return (SubmissionFileRecord?)null;
            }

            return new SubmissionFileRecord(envelope, download.Value.Details?.ETag.ToString());
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return (SubmissionFileRecord?)null;
        }
        catch (Exception ex)
        {
            instrumentation.EnvelopeReadFailed(submissionId, fileId, ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<IReadOnlyList<SubmissionFileRecord>>> ListEnvelopesAsync(
        Guid submissionId,
        CancellationToken cancellationToken = default)
    {
        if (requestCache is not null && requestCache.TryGetFileEnvelopes(submissionId, out var scopedRecords))
        {
            return Result<IReadOnlyList<SubmissionFileRecord>>.Success(scopedRecords);
        }

        if (ExecutionScope.Current is { } activeScope &&
            activeScope.TryGetExtension<ScopedEnvelopeListCache>(out var cachedList) &&
            cachedList.SubmissionId == submissionId)
        {
            return Result<IReadOnlyList<SubmissionFileRecord>>.Success(cachedList.Records);
        }

        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            var exists = await container.ExistsAsync(cancellationToken);
            if (exists?.Value != true)
            {
                return Array.Empty<SubmissionFileRecord>();
            }

            var prefix = SubmissionBlobPathResolver.ResolveSubmissionFileMetaPrefix(submissionId);
            var blobNames = new List<string>();

            await foreach (var blobItem in container.GetBlobsAsync(
                traits: BlobTraits.Metadata,
                states: BlobStates.None,
                prefix: prefix,
                cancellationToken: cancellationToken))
            {
                if (blobItem.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    blobNames.Add(blobItem.Name);
                }
            }

            if (blobNames.Count == 0)
            {
                IReadOnlyList<SubmissionFileRecord> empty = Array.Empty<SubmissionFileRecord>();
                ExecutionScope.Current?.SetExtension(new ScopedEnvelopeListCache(submissionId, empty));
                return Result<IReadOnlyList<SubmissionFileRecord>>.Success(empty);
            }

            var records = new ConcurrentBag<SubmissionFileRecord>();
            await Parallel.ForEachAsync(
                blobNames,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = 8,
                    CancellationToken = cancellationToken
                },
                async (blobName, ct) =>
                {
                    var blobClient = container.GetBlobClient(blobName);
                    try
                    {
                        var download = await blobClient.DownloadContentAsync(ct);
                        if (download?.Value is null)
                        {
                            return;
                        }

                        var envelope = JsonSerializer.Deserialize<SubmissionFileEnvelope>(
                            download.Value.Content.ToString(),
                            EnvelopeJsonOptions);
                        if (envelope is null)
                        {
                            return;
                        }

                        records.Add(new SubmissionFileRecord(envelope, download.Value.Details?.ETag.ToString()));
                    }
                    catch (RequestFailedException ex) when (ex.Status == 404)
                    {
                        // Skip concurrently deleted blob if any
                    }
                });

            IReadOnlyList<SubmissionFileRecord> ordered = records
                .OrderBy(r => r.Envelope.CreatedAtUtc)
                .ThenBy(r => r.Envelope.FileId)
                .ToArray();

            requestCache?.SetFileEnvelopes(submissionId, ordered);
            ExecutionScope.Current?.SetExtension(new ScopedEnvelopeListCache(submissionId, ordered));
            return Result<IReadOnlyList<SubmissionFileRecord>>.Success(ordered);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return Array.Empty<SubmissionFileRecord>();
        }
        catch (Exception ex)
        {
            instrumentation.EnvelopeListFailed(submissionId, ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<SubmissionFileContentStream>> OpenContentReadAsync(
        Guid submissionId,
        Guid fileId,
        string fileName,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            var blobName = SubmissionBlobPathResolver.BuildSubmissionFileContentBlobName(submissionId, fileId);
            var blobClient = container.GetBlobClient(blobName);

            var properties = await blobClient.GetPropertiesAsync(cancellationToken: cancellationToken);
            var contentLength = properties.Value.ContentLength;
            var etag = properties.Value.ETag.ToString();
            var resolvedContentType = !string.IsNullOrWhiteSpace(contentType)
                ? contentType
                : properties.Value.ContentType ?? "application/octet-stream";

            var stream = await blobClient.OpenReadAsync(
                new BlobOpenReadOptions(allowModifications: false),
                cancellationToken);

            return new SubmissionFileContentStream(
                Content: stream,
                ContentType: resolvedContentType,
                ContentLength: contentLength,
                FileName: fileName,
                ETag: etag);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return Error.NotFound(ErrorCodes.FileNotFound, new { SubmissionId = submissionId, FileId = fileId });
        }
        catch (Exception ex)
        {
            instrumentation.ContentReadFailed(submissionId, fileId, ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<string>> SaveContentAsync(
        Guid submissionId,
        Guid fileId,
        Stream contentStream,
        string contentType,
        string sha256,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentStream);

        try
        {
            var containerName = options.Value.PayloadContainerName;
            var container = containerEnsurer is not null
                ? await containerEnsurer.GetEnsuredContainerAsync(blobServiceClient, containerName, PublicAccessType.None, cancellationToken)
                : await EnsureContainerFallbackAsync(containerName, cancellationToken);

            var blobName = SubmissionBlobPathResolver.BuildSubmissionFileContentBlobName(submissionId, fileId);
            var blobClient = container.GetBlobClient(blobName);

            var uploadOptions = new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders
                {
                    ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType
                },
                Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["sha256"] = sha256,
                    ["file_id"] = fileId.ToString(),
                    ["submission_id"] = submissionId.ToString()
                }
            };

            await blobClient.UploadAsync(contentStream, uploadOptions, cancellationToken);
            instrumentation.ContentSaved(submissionId, fileId, blobName, sha256);
            return blobName;
        }
        catch (Exception ex)
        {
            instrumentation.ContentSaveFailed(submissionId, fileId, ex.Message);
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    public async Task<Result<bool>> ContentExistsAsync(
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            var blobName = SubmissionBlobPathResolver.BuildSubmissionFileContentBlobName(submissionId, fileId);
            var blobClient = container.GetBlobClient(blobName);
            var response = await blobClient.ExistsAsync(cancellationToken);
            return response?.Value == true;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return false;
        }
        catch (Exception ex)
        {
            instrumentation.ContentReadFailed(submissionId, fileId, ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<bool>> DeleteContentAsync(
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            var blobName = SubmissionBlobPathResolver.BuildSubmissionFileContentBlobName(submissionId, fileId);
            var blobClient = container.GetBlobClient(blobName);

            var response = await blobClient.DeleteIfExistsAsync(
                DeleteSnapshotsOption.IncludeSnapshots,
                cancellationToken: cancellationToken);

            return response?.Value == true;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return false;
        }
        catch (Exception ex)
        {
            instrumentation.ContentDeleteFailed(submissionId, fileId, ex.Message);
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    public async Task<Result<SubmissionFileManifest?>> ReadManifestAsync(
        string processedBundlePrefix,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(processedBundlePrefix))
        {
            return (SubmissionFileManifest?)null;
        }

        var blobName = SubmissionBlobPathResolver.BuildProcessedManifestBlobName(processedBundlePrefix);
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.ProcessedContainerName);
            var blobClient = container.GetBlobClient(blobName);
            var download = await blobClient.DownloadContentAsync(cancellationToken);
            if (download?.Value is null)
            {
                return (SubmissionFileManifest?)null;
            }

            var manifest = JsonSerializer.Deserialize(
                download.Value.Content.ToString(),
                CamelCasePersistenceJsonSerializerContext.Default.SubmissionFileManifest);

            return manifest;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return (SubmissionFileManifest?)null;
        }
        catch (Exception ex)
        {
            instrumentation.ManifestReadFailed(blobName, ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    private async Task<BlobContainerClient> EnsureContainerFallbackAsync(
        string containerName,
        CancellationToken cancellationToken)
    {
        var container = blobServiceClient.GetBlobContainerClient(containerName);
        if (!_ensuredContainers.ContainsKey(containerName))
        {
            await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);
            _ensuredContainers.TryAdd(containerName, true);
        }

        return container;
    }
}
