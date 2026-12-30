using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence;

public class BlobSubmissionInfrastructure(
    BlobServiceClient blobServiceClient,
    IOptions<BlobSubmissionRepositoryOptions> options,
    IIdentifierIndexRepository identifierIndexRepository,
    BlobSubmissionInfrastructureInstrumentation instrumentation,
    IOptions<ValidationOptions> validationOptions,
    ISubmissionFileStore? fileStore = null,
    IOptions<FileManagementOptions>? fileOptions = null,
    ISubmissionRequestCache? requestCache = null
) : ICommandSubmissionInfrastructure
{
    private sealed record ScopedDraftChunksCache(
        Guid SubmissionId,
        IReadOnlyList<SubmissionDraftItem> Chunks,
        bool HasTimestampedChunks);

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };
    private readonly string _defaultIdentifierType =
        validationOptions.Value.DefaultIdentifierType is { Length: > 0 } dt
            ? dt
            : SchemaIdentifierConfig.NoneType;

    public async Task<Result<Guid>> CreateSessionAsync(SubmissionSession session, CancellationToken cancellationToken = default)
    {
        var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
        var blobClient =
            container.GetBlobClient(options.Value.SessionBlobNameFormat.FormatWith(new { session.SubmissionId }));

        try
        {
            await UploadSessionBlobAsync(blobClient, session, cancellationToken);
            instrumentation.SessionCreated(session.SubmissionId, session.SchemaName, session.EffectiveSchemaVersion);
            return session.SubmissionId;
        }
        catch (Exception ex)
        {
            instrumentation.StorageOperationFailed(nameof(CreateSessionAsync), ex.Message);
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    public async Task<Result<SubmissionSession>> GetSessionAsync(Guid submissionId, CancellationToken cancellationToken = default)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            var client = container.GetBlobClient(options.Value.SessionBlobNameFormat.FormatWith(new { submissionId }));

            if (!(await client.ExistsAsync(cancellationToken)))
            {
                instrumentation.SessionNotFound(submissionId);
                return Error.NotFound(ErrorCodes.SubmissionNotFound, new { submissionId });
            }

            var response = await client.DownloadContentAsync(cancellationToken);
            var session = JsonSerializer.Deserialize<SubmissionSession>(response.Value.Content.ToString());

            if (session is null)
            {
                return Error.Failure(ErrorCodes.StorageSerialisationError, new { Message = DomainMessages.SessionMetadataDeserialisationFailed });
            }

            instrumentation.SessionRetrieved(submissionId);
            return session;
        }
        catch (Exception ex)
        {
            instrumentation.StorageOperationFailed(nameof(GetSessionAsync), ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public Task<Result> SaveDraftAsync(SaveDraftCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return SaveDraftPayloadAsync(command.SubmissionId, command.RawPayloadJson, command.KeyedArrayRules, cancellationToken);
    }

    public Task<Result<string>> PromoteAsync(PromoteSubmissionCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return PromoteToProcessedAsync(
            command.SubmissionId,
            command.IdentifierType,
            command.IdentifierValue,
            command.SchemaName,
            command.SchemaVersion,
            command.UpdateIdentifierIndex,
            command.ResolvedSemanticVersion,
            command.OverridePayloadJson,
            cancellationToken);
    }

    public Task<Result> SaveDraftPayloadAsync(
        Guid submissionId,
        string rawPayloadJson,
        CancellationToken cancellationToken = default)
    {
        return SaveDraftPayloadAsync(submissionId, rawPayloadJson, keyedArrayRules: null, cancellationToken);
    }

    public async Task<Result> SaveDraftPayloadAsync(
        Guid submissionId,
        string rawPayloadJson,
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules,
        CancellationToken cancellationToken = default)
    {
        var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
        var payloadBlob =
            container.GetBlobClient(options.Value.PayloadBlobNameFormat.FormatWith(new { submissionId }));

        string? previousDraftJson = null;
        var hadExistingDraft = false;
        Response<BlobContentInfo>? draftUpload = null;
        BlobClient? newChunkBlob = null;
        var chunkUploaded = false;

        try
        {
            List<SubmissionDraftItem> existingChunks;
            var reusedTimestampedChunksFromScope = false;

            if (requestCache is not null &&
                requestCache.TryGetDraftChunks(submissionId, out var scopedCachedChunks, out var scopedHasTimestamped) &&
                scopedHasTimestamped)
            {
                existingChunks = scopedCachedChunks.ToList();
                reusedTimestampedChunksFromScope = true;
            }
            else if (ExecutionScope.Current is { } activeScope &&
                activeScope.TryGetExtension<ScopedDraftChunksCache>(out var cachedDrafts) &&
                cachedDrafts.SubmissionId == submissionId &&
                cachedDrafts.HasTimestampedChunks)
            {
                existingChunks = cachedDrafts.Chunks.ToList();
                reusedTimestampedChunksFromScope = true;
            }
            else
            {
                existingChunks = await GetDraftChunkItemsSafeAsync(container, submissionId, cancellationToken);
            }

            const int maxDraftChunksPerSubmission = 200;
            if (existingChunks.Count >= maxDraftChunksPerSubmission)
            {
                return Error.Validation(
                    ErrorCodes.PayloadTooManyDraftChunks,
                    new { Message = $"Submission has reached the maximum permitted number of draft chunks ({maxDraftChunksPerSubmission})." });
            }

            // Only check/download legacy draft.json when there are no timestamped chunks yet
            // (eliminates 2 redundant Blob RTs on every chunk #2+ PUT).
            if (!reusedTimestampedChunksFromScope && existingChunks.Count == 0 &&
                (await payloadBlob.ExistsAsync(cancellationToken))?.Value == true)
            {
                var existingDraftResponse = await payloadBlob.DownloadContentAsync(cancellationToken);
                if (existingDraftResponse?.Value is not null)
                {
                    hadExistingDraft = true;
                    previousDraftJson = existingDraftResponse.Value.Content.ToString();
                }
            }

            // Preserve any legacy draft.json as chunk #0 when transitioning to timestamped chunks
            if (existingChunks.Count == 0 && hadExistingDraft && !string.IsNullOrWhiteSpace(previousDraftJson))
            {
                var legacyTimestamp = DateTimeOffset.UtcNow.AddTicks(-1);
                var legacyChunkName = SubmissionBlobPathResolver.BuildTimestampedDraftBlobName(
                    options.Value.DraftBlobPrefixFormat,
                    submissionId,
                    legacyTimestamp,
                    Guid.CreateVersion7());
                var legacyChunkBlob = container.GetBlobClient(legacyChunkName);
                await UploadTimestampedDraftChunkAsync(legacyChunkBlob, submissionId, legacyTimestamp, previousDraftJson, cancellationToken);
                existingChunks =
                [
                    new SubmissionDraftItem(legacyChunkName, legacyTimestamp, previousDraftJson, Encoding.UTF8.GetByteCount(previousDraftJson))
                ];
            }

            string snapshotJson;
            if (requestCache is not null &&
                requestCache.TryGetPrecomputedSnapshot(submissionId, rawPayloadJson, out var cachedSnapshot))
            {
                snapshotJson = cachedSnapshot;
            }
            else if (ExecutionScope.Current is { } snapScope &&
                snapScope.TryGetExtension<PrecomputedDraftSnapshot>(out var precomputed) &&
                precomputed.SubmissionId == submissionId &&
                string.Equals(precomputed.RawChunkJson, rawPayloadJson, StringComparison.Ordinal))
            {
                snapshotJson = precomputed.MergedSnapshotJson;
            }
            else
            {
                var allPayloads = existingChunks
                    .Select(c => c.PayloadJson)
                    .Append(rawPayloadJson)
                    .ToList();

                var mergedResult = DraftPayloadMerger.MergeJsonPayloads(allPayloads, keyedArrayRules);
                snapshotJson = mergedResult.IsSuccess ? mergedResult.Value : rawPayloadJson;
            }

            var chunkTimestamp = DateTimeOffset.UtcNow;
            var chunkBlobName = SubmissionBlobPathResolver.BuildTimestampedDraftBlobName(
                options.Value.DraftBlobPrefixFormat,
                submissionId,
                chunkTimestamp,
                Guid.CreateVersion7());
            newChunkBlob = container.GetBlobClient(chunkBlobName);

            // Upload the immutable timestamped chunk and merged draft.json snapshot concurrently.
            var chunkUploadTask = UploadTimestampedDraftChunkAsync(newChunkBlob, submissionId, chunkTimestamp, rawPayloadJson, cancellationToken);
            var draftUploadTask = UploadDraftPayloadBlobAsync(payloadBlob, submissionId, snapshotJson, cancellationToken);
            await Task.WhenAll(chunkUploadTask, draftUploadTask);
            chunkUploaded = true;
            draftUpload = draftUploadTask.Result;

            requestCache?.ClearDraftCaches(submissionId);
            ExecutionScope.Current?.RemoveExtension<ScopedDraftChunksCache>();
            ExecutionScope.Current?.RemoveExtension<PrecomputedDraftSnapshot>();

            instrumentation.DraftPayloadSaved(submissionId);
            return Result.Success();
        }
        catch (Exception ex)
        {
            if (chunkUploaded && newChunkBlob is not null)
            {
                await SafeDeleteIfExistsAsync(newChunkBlob);
            }

            if (draftUpload?.HasValue == true)
            {
                await RollbackDraftPayloadAsync(payloadBlob, submissionId, hadExistingDraft, previousDraftJson);
            }

            instrumentation.StorageOperationFailed(nameof(SaveDraftPayloadAsync), ex.Message);
            return Error.Failure(ErrorCodes.StorageUploadFailed, new { ex.Message });
        }
    }

    public async Task<Result<string>> GetDraftPayloadAsync(Guid submissionId, CancellationToken cancellationToken = default)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            var client = container.GetBlobClient(options.Value.PayloadBlobNameFormat.FormatWith(new { submissionId }));

            if (!(await client.ExistsAsync(cancellationToken)))
            {
                instrumentation.DraftPayloadNotFound(submissionId);
                return Error.Failure(ErrorCodes.SubmissionNotFound, new { submissionId });
            }

            // Read the merged draft.json snapshot directly so keyed-array merges written by SaveDraftPayloadAsync
            // are preserved rather than clobbered by RFC 7396 chunk re-merging.
            var response = await client.DownloadContentAsync(cancellationToken);
            var snapshot = response.Value.Content.ToString();
            if (!string.IsNullOrWhiteSpace(snapshot))
            {
                instrumentation.DraftPayloadRetrieved(submissionId);
                return snapshot;
            }

            var chunks = await GetDraftChunkItemsSafeAsync(container, submissionId, cancellationToken);
            if (chunks.Count > 0)
            {
                var merged = DraftPayloadMerger.Merge(chunks);
                if (merged.IsSuccess)
                {
                    instrumentation.DraftPayloadRetrieved(submissionId);
                    return merged.Value;
                }
            }

            instrumentation.DraftPayloadRetrieved(submissionId);
            return snapshot;
        }
        catch (Exception ex)
        {
            instrumentation.StorageOperationFailed(nameof(GetDraftPayloadAsync), ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<IReadOnlyList<SubmissionDraftItem>>> GetDraftItemsAsync(
        Guid submissionId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            var exists = await container.ExistsAsync(cancellationToken);
            if (exists is null || !exists.Value)
            {
                return Array.Empty<SubmissionDraftItem>();
            }

            var chunks = await GetDraftChunkItemsSafeAsync(container, submissionId, cancellationToken);
            if (chunks.Count > 0)
            {
                requestCache?.SetDraftChunks(submissionId, chunks, hasTimestampedChunks: true);
                ExecutionScope.Current?.SetExtension(new ScopedDraftChunksCache(submissionId, chunks, HasTimestampedChunks: true));
                return chunks;
            }

            var legacyBlobName = options.Value.PayloadBlobNameFormat.FormatWith(new { submissionId });
            var legacyBlob = container.GetBlobClient(legacyBlobName);
            if ((await legacyBlob.ExistsAsync(cancellationToken))?.Value == true)
            {
                var props = await legacyBlob.GetPropertiesAsync(cancellationToken: cancellationToken);
                var download = await legacyBlob.DownloadContentAsync(cancellationToken);
                var content = download.Value.Content.ToString();
                var timestamp = SubmissionBlobPathResolver.TryReadTimestampFromMetadata(props.Value.Metadata, "last_saved_at_utc")
                                ?? props.Value.LastModified;

                var legacyItems = new SubmissionDraftItem[]
                {
                    new(legacyBlobName, timestamp, content, Encoding.UTF8.GetByteCount(content))
                };
                ExecutionScope.Current?.SetExtension(new ScopedDraftChunksCache(submissionId, legacyItems, HasTimestampedChunks: false));
                return legacyItems;
            }

            ExecutionScope.Current?.SetExtension(new ScopedDraftChunksCache(submissionId, Array.Empty<SubmissionDraftItem>(), HasTimestampedChunks: false));
            return Array.Empty<SubmissionDraftItem>();
        }
        catch (Exception ex)
        {
            instrumentation.StorageOperationFailed(nameof(GetDraftItemsAsync), ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result<(int Count, DateTimeOffset? LastDraftAtUtc)>> GetDraftSummaryAsync(
        Guid submissionId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
            var exists = await container.ExistsAsync(cancellationToken);
            if (exists is null || !exists.Value)
            {
                return (0, (DateTimeOffset?)null);
            }

            var (count, lastDraftAtUtc) = await GetDraftChunkSummaryMetadataOnlyAsync(container, submissionId, cancellationToken);
            if (count > 0)
            {
                return (count, lastDraftAtUtc);
            }

            var legacyBlobName = options.Value.PayloadBlobNameFormat.FormatWith(new { submissionId });
            var legacyBlob = container.GetBlobClient(legacyBlobName);
            if ((await legacyBlob.ExistsAsync(cancellationToken))?.Value == true)
            {
                var props = await legacyBlob.GetPropertiesAsync(cancellationToken: cancellationToken);
                var timestamp = SubmissionBlobPathResolver.TryReadTimestampFromMetadata(props.Value.Metadata, "last_saved_at_utc")
                                ?? props.Value.LastModified;
                return (1, timestamp);
            }

            return (0, (DateTimeOffset?)null);
        }
        catch (Exception ex)
        {
            instrumentation.StorageOperationFailed(nameof(GetDraftSummaryAsync), ex.Message);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public Task<Result<string>> PromoteToProcessedAsync(
        Guid submissionId,
        string? identifierType,
        string? identifierValue,
        string schemaName,
        int schemaVersion,
        CancellationToken cancellationToken = default)
    {
        return PromoteToProcessedAsync(
            submissionId,
            identifierType,
            identifierValue,
            schemaName,
            schemaVersion,
            updateIdentifierIndex: false,
            cancellationToken);
    }

    public Task<Result<string>> PromoteToProcessedAsync(
        Guid submissionId,
        string? identifierType,
        string? identifierValue,
        string schemaName,
        int schemaVersion,
        bool updateIdentifierIndex,
        CancellationToken cancellationToken = default)
    {
        return PromoteToProcessedAsync(
            submissionId,
            identifierType,
            identifierValue,
            schemaName,
            schemaVersion,
            updateIdentifierIndex,
            resolvedSemanticVersion: null,
            cancellationToken);
    }

    public Task<Result<string>> PromoteToProcessedAsync(
        Guid submissionId,
        string? identifierType,
        string? identifierValue,
        string schemaName,
        int schemaVersion,
        bool updateIdentifierIndex,
        string? resolvedSemanticVersion,
        CancellationToken cancellationToken = default)
    {
        return PromoteToProcessedAsync(
            submissionId,
            identifierType,
            identifierValue,
            schemaName,
            schemaVersion,
            updateIdentifierIndex,
            resolvedSemanticVersion,
            overridePayloadJson: null,
            cancellationToken);
    }

    public async Task<Result<string>> PromoteToProcessedAsync(
        Guid submissionId,
        string? identifierType,
        string? identifierValue,
        string schemaName,
        int schemaVersion,
        bool updateIdentifierIndex,
        string? resolvedSemanticVersion,
        string? overridePayloadJson,
        CancellationToken cancellationToken = default)
    {
        var payloadContainer = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
        var draftBlob = payloadContainer.GetBlobClient(options.Value.PayloadBlobNameFormat.FormatWith(new { submissionId }));
        var sessionBlob = payloadContainer.GetBlobClient(options.Value.SessionBlobNameFormat.FormatWith(new { submissionId }));

        var targetBlobName = SubmissionBlobPathResolver.ResolveProcessedBundlePayloadBlobName(
            options.Value.ProcessedBlobNameFormat,
            identifierType,
            identifierValue,
            schemaName,
            schemaVersion,
            submissionId,
            _defaultIdentifierType);

        var bundlePrefix = SubmissionBlobPathResolver.ResolveProcessedBundlePrefix(
            options.Value.ProcessedBlobNameFormat,
            identifierType,
            identifierValue,
            schemaName,
            schemaVersion,
            submissionId,
            _defaultIdentifierType);

        var processedContainer = blobServiceClient.GetBlobContainerClient(options.Value.ProcessedContainerName);
        var processedBlob = processedContainer.GetBlobClient(targetBlobName);

        var uploadedBundleBlobs = new ConcurrentBag<BlobClient>();
        SubmissionSession? originalSessionSnapshot = null;
        var sessionUpdated = false;
        BlobLeaseClient? sessionLeaseClient = null;
        string? sessionLeaseId = null;

        try
        {
            // Serialize concurrent finalisation attempts via an Azure Blob Lease on session.json
            // (gracefully skipped for non-lease test mocks).
            try
            {
                sessionLeaseClient = sessionBlob.GetBlobLeaseClient();
                var leaseResponse = await sessionLeaseClient.AcquireAsync(TimeSpan.FromSeconds(30), cancellationToken: cancellationToken);
                sessionLeaseId = leaseResponse?.Value?.LeaseId;
            }
            catch (RequestFailedException leaseEx) when (leaseEx.Status == 409)
            {
                return Error.Conflict(
                    ErrorCodes.SubmissionAlreadyFinalised,
                    new { submissionId, Message = "Submission finalisation is already in progress." });
            }
            catch (RequestFailedException leaseEx) when (leaseEx.Status == 404)
            {
                sessionLeaseClient = null;
            }
            catch (Exception) when (sessionLeaseClient is null || sessionLeaseId is null)
            {
                sessionLeaseClient = null;
            }

            if (!(await draftBlob.ExistsAsync(cancellationToken)))
            {
                instrumentation.DraftPayloadNotFound(submissionId);
                return Error.Failure(ErrorCodes.PayloadEmpty, new { submissionId });
            }

            string draftContent;
            int draftChunkCount;
            if (!string.IsNullOrWhiteSpace(overridePayloadJson))
            {
                draftContent = overridePayloadJson;
                if (ExecutionScope.Current is { } scopeChunks &&
                    scopeChunks.TryGetExtension<ScopedDraftChunksCache>(out var cached) &&
                    cached.SubmissionId == submissionId &&
                    cached.HasTimestampedChunks)
                {
                    draftChunkCount = cached.Chunks.Count;
                }
                else
                {
                    var (metaCount, _) = await GetDraftChunkSummaryMetadataOnlyAsync(payloadContainer, submissionId, cancellationToken);
                    draftChunkCount = metaCount;
                }
            }
            else
            {
                List<SubmissionDraftItem> chunks;
                if (ExecutionScope.Current is { } scopeChunks &&
                    scopeChunks.TryGetExtension<ScopedDraftChunksCache>(out var cached) &&
                    cached.SubmissionId == submissionId &&
                    cached.HasTimestampedChunks)
                {
                    chunks = cached.Chunks.ToList();
                }
                else
                {
                    chunks = await GetDraftChunkItemsSafeAsync(payloadContainer, submissionId, cancellationToken);
                }

                draftChunkCount = chunks.Count;
                if (chunks.Count > 0)
                {
                    var merged = DraftPayloadMerger.Merge(chunks);
                    draftContent = merged.IsSuccess
                        ? merged.Value
                        : (await draftBlob.DownloadContentAsync(cancellationToken)).Value.Content.ToString();
                }
                else
                {
                    draftContent = (await draftBlob.DownloadContentAsync(cancellationToken)).Value.Content.ToString();
                }
            }

            var promotedAtUtc = DateTimeOffset.UtcNow;

            // 1. Capture an immutable promotion snapshot of Ready file envelopes and verify Core draft binaries exist.
            var promotionSnapshot = new List<(SubmissionFileEnvelope Envelope, string? ETag, string ContentBlobName, string TargetBlobName, string RelativePath)>();
            var rejectedManifestEntries = new List<RedactedRejectedFileEntry>();
            string? manifestBlobPath = null;

            if (fileStore is not null)
            {
                var envelopesResult = await fileStore.ListEnvelopesAsync(submissionId, cancellationToken);
                if (envelopesResult.IsFailure)
                {
                    return envelopesResult.Error;
                }

                var includeRejected = fileOptions?.Value.IncludeRejectedMentionsInManifest ?? true;
                foreach (var rec in envelopesResult.Value)
                {
                    var env = rec.Envelope;
                    var effectiveStatus = env.GetEffectiveStatus(promotedAtUtc);

                    if (effectiveStatus == SubmissionFileStatus.Ready)
                    {
                        var contentBlobName = env.PayloadContentBlobName
                                              ?? SubmissionBlobPathResolver.BuildSubmissionFileContentBlobName(submissionId, env.FileId);
                        var contentBlob = payloadContainer.GetBlobClient(contentBlobName);
                        if ((await contentBlob.ExistsAsync(cancellationToken))?.Value != true)
                        {
                            return Error.Failure(
                                ErrorCodes.StoragePromotionFailed,
                                new { Message = $"Verified Core draft binary '{contentBlobName}' for file '{env.FileId}' is missing." });
                        }

                        var targetFileBlobName = SubmissionBlobPathResolver.BuildProcessedFileBlobName(
                            bundlePrefix,
                            env.FileId,
                            env.SanitisedFileName);
                        var relativePath = $"files/{env.FileId}_{SubmissionBlobPathResolver.SanitiseBlobPathSegment(env.SanitisedFileName)}";

                        promotionSnapshot.Add((env, rec.ETag, contentBlobName, targetFileBlobName, relativePath));
                    }
                    else if (includeRejected &&
                             effectiveStatus is SubmissionFileStatus.Unsafe or
                                 SubmissionFileStatus.Invalid or
                                 SubmissionFileStatus.ScanFailed or
                                 SubmissionFileStatus.Expired)
                    {
                        rejectedManifestEntries.Add(new RedactedRejectedFileEntry
                        {
                            FileId = env.FileId,
                            FileName = env.SanitisedFileName,
                            Status = effectiveStatus,
                            Category = env.Category,
                            FailureCode = env.PublicFailureCode,
                            FailureReason = env.PublicFailureReason,
                            CreatedAtUtc = env.CreatedAtUtc,
                            BinaryDeletedAtUtc = env.BinaryDeletedAtUtc
                        });
                    }
                }
            }

            // 2. Copy each clean binary to processed/{bundlePrefix}files/{fileId}_{sanitisedName} in bounded parallel
            var promotedManifestBag = new ConcurrentBag<PromotedSubmissionFileEntry>();
            await Parallel.ForEachAsync(
                promotionSnapshot,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = 8,
                    CancellationToken = cancellationToken
                },
                async (item, ct) =>
                {
                    var sourceContentBlob = payloadContainer.GetBlobClient(item.ContentBlobName);
                    var targetFileBlob = processedContainer.GetBlobClient(item.TargetBlobName);

                    await using var sourceStream = await sourceContentBlob.OpenReadAsync(
                        new BlobOpenReadOptions(allowModifications: false),
                        ct);

                    var fileUploadOptions = new BlobUploadOptions
                    {
                        HttpHeaders = new BlobHttpHeaders
                        {
                            ContentType = item.Envelope.DetectedContentType ?? item.Envelope.DeclaredContentType
                        },
                        Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["file_id"] = item.Envelope.FileId.ToString(),
                            ["submission_id"] = submissionId.ToString(),
                            ["sha256"] = item.Envelope.OriginalSha256 ?? string.Empty
                        }
                    };

                    await targetFileBlob.UploadAsync(sourceStream, fileUploadOptions, ct);
                    uploadedBundleBlobs.Add(targetFileBlob);

                    promotedManifestBag.Add(new PromotedSubmissionFileEntry
                    {
                        FileId = item.Envelope.FileId,
                        FileName = item.Envelope.SanitisedFileName,
                        Extension = item.Envelope.Extension,
                        ContentType = item.Envelope.DetectedContentType ?? item.Envelope.DeclaredContentType,
                        ActualSizeBytes = item.Envelope.EffectiveSizeBytes,
                        Sha256 = item.Envelope.OriginalSha256 ?? string.Empty,
                        RelativePath = item.RelativePath,
                        Category = item.Envelope.Category,
                        ClientMetadata = item.Envelope.ClientMetadata,
                        ExtractedMetadata = item.Envelope.ExtractedMetadata,
                        CreatedAtUtc = item.Envelope.CreatedAtUtc,
                        ReadyAtUtc = item.Envelope.ReadyAtUtc,
                        PromotedAtUtc = promotedAtUtc
                    });
                });

            var promotedManifestEntries = promotedManifestBag
                .OrderBy(e => e.CreatedAtUtc)
                .ThenBy(e => e.FileId)
                .ToList();

            // 3. Write processed/{bundlePrefix}manifest.json from the exact promoted snapshot
            if (promotedManifestEntries.Count > 0 || rejectedManifestEntries.Count > 0)
            {
                manifestBlobPath = SubmissionBlobPathResolver.BuildProcessedManifestBlobName(bundlePrefix);
                var manifest = new SubmissionFileManifest
                {
                    SubmissionId = submissionId,
                    SchemaName = schemaName,
                    SchemaVersion = schemaVersion,
                    FinalisedAtUtc = promotedAtUtc,
                    Files = promotedManifestEntries,
                    RejectedFiles = rejectedManifestEntries
                };

                var manifestBlob = processedContainer.GetBlobClient(manifestBlobPath);
                var manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, ManifestJsonOptions));
                using var manifestStream = new MemoryStream(manifestBytes);
                await manifestBlob.UploadAsync(
                    manifestStream,
                    new BlobUploadOptions
                    {
                        HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" }
                    },
                    cancellationToken);
                uploadedBundleBlobs.Add(manifestBlob);
            }

            // 4. Copy all existing audit entries into processed/{bundlePrefix}audit/
            await CopyExistingAuditBlobsToBundleAsync(
                payloadContainer,
                processedContainer,
                submissionId,
                bundlePrefix,
                uploadedBundleBlobs,
                cancellationToken);

            // 5. Transition payloads/{submissionId}/session.json to Finalised and write processed/{bundlePrefix}session.json
            var sessionResult = await GetSessionAsync(submissionId, cancellationToken);
            if (sessionResult.IsSuccess)
            {
                var session = sessionResult.Value;
                if (session.IsFinalised)
                {
                    await RollbackBundleBlobsAsync(uploadedBundleBlobs);
                    return Error.Forbidden(ErrorCodes.SubmissionAlreadyFinalised);
                }

                // Keep a pre-finalised snapshot so if any subsequent step fails, session.json is restored to Draft
                originalSessionSnapshot = JsonSerializer.Deserialize<SubmissionSession>(JsonSerializer.Serialize(session));

                var effectiveSemVer = resolvedSemanticVersion is not null
                    ? resolvedSemanticVersion
                    : schemaVersion == session.ResolvedSchemaVersion
                        ? session.ResolvedSemanticVersion
                        : null;
                session.RecordResolvedSchemaVersion(schemaVersion, effectiveSemVer);
                session.Finalise(bundlePrefix);
                if (!string.IsNullOrWhiteSpace(identifierValue))
                {
                    session.AssignIdentifier(identifierType, identifierValue);
                }

                await UploadSessionBlobAsync(sessionBlob, session, cancellationToken, sessionLeaseId);
                sessionUpdated = true;
                requestCache?.SetSession(session);
                ExecutionScope.Current?.SetExtension(session);

                // Write session envelope copy inside the self-contained processed bundle folder
                var bundleSessionBlob = processedContainer.GetBlobClient(
                    SubmissionBlobPathResolver.BuildProcessedSessionBlobName(bundlePrefix));
                if (bundleSessionBlob is not null)
                {
                    await UploadSessionBlobAsync(bundleSessionBlob, session, cancellationToken);
                    uploadedBundleBlobs.Add(bundleSessionBlob);
                }
            }

            // 6. Write processed/{bundlePrefix}payload.json STRICTLY LAST so downstream CDE triggers never race
            var sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(draftContent)));

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(draftContent));
            var metadata = new Dictionary<string, string>
            {
                ["submission_id"] = submissionId.ToString(),
                ["schema_name"] = schemaName,
                ["schema_version"] = schemaVersion.ToString(),
                ["payload_sha256"] = sha256,
                ["status"] = ProcessedArtifactStatus.ReadyForCde.ToString(),
                ["finalized_at_utc"] = promotedAtUtc.ToString("O"),
                ["has_attachments"] = (promotedManifestEntries.Count > 0).ToString().ToLowerInvariant(),
                ["attachment_count"] = promotedManifestEntries.Count.ToString(CultureInfo.InvariantCulture)
            };

            if (!string.IsNullOrWhiteSpace(manifestBlobPath))
            {
                metadata["manifest_blob_path"] = manifestBlobPath;
            }

            if (!string.IsNullOrWhiteSpace(resolvedSemanticVersion))
            {
                metadata["resolved_semantic_version"] = resolvedSemanticVersion.Trim();
            }

            if (draftChunkCount > 0)
            {
                metadata["draft_chunk_count"] = draftChunkCount.ToString(CultureInfo.InvariantCulture);
            }

            if (!string.IsNullOrWhiteSpace(identifierValue))
            {
                metadata["identifier"] = identifierValue.Trim();
                if (!string.IsNullOrWhiteSpace(identifierType))
                {
                    metadata["identifier_type"] = identifierType.Trim();
                }
            }

            var uploadOptions = new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                Metadata = metadata,
                Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }
            };

            var processedUpload = await processedBlob.UploadAsync(stream, uploadOptions, cancellationToken);
            if (processedUpload?.HasValue == true || processedUpload is not null)
            {
                uploadedBundleBlobs.Add(processedBlob);
            }

            // 7. Transition promoted file envelopes to Promoted ONLY after payload.json succeeds (in bounded parallel)
            if (fileStore is not null && promotionSnapshot.Count > 0)
            {
                await Parallel.ForEachAsync(
                    promotionSnapshot,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = 8,
                        CancellationToken = cancellationToken
                    },
                    async (item, ct) =>
                    {
                        item.Envelope.MarkPromoted(promotedAtUtc, item.TargetBlobName);
                        var envSave = await fileStore.SaveEnvelopeAsync(item.Envelope, expectedETag: item.ETag, ct);
                        if (envSave.IsFailure)
                        {
                            instrumentation.StorageOperationFailed(
                                nameof(ISubmissionFileStore.SaveEnvelopeAsync),
                                envSave.Error.Description ?? envSave.Error.Code);
                        }
                    });
            }

            // Best-effort cleanup of the working draft.json snapshot; timestamped chunks under drafts/ remain for Admin inspection
            await SafeDeleteIfExistsAsync(draftBlob);

            if (updateIdentifierIndex && !string.IsNullOrWhiteSpace(identifierValue))
            {
                var effectiveType = string.IsNullOrWhiteSpace(identifierType)
                    ? _defaultIdentifierType
                    : identifierType.Trim();

                var indexEntry = new IdentifierIndexEntry(
                    SubmissionId: submissionId,
                    SchemaName: schemaName,
                    SchemaVersion: schemaVersion,
                    Status: SubmissionLifecycleState.Finalised,
                    UpdatedAtUtc: DateTimeOffset.UtcNow,
                    PayloadPath: targetBlobName,
                    ProcessedBundlePrefix: bundlePrefix,
                    OwnerOrgKey: originalSessionSnapshot?.OwnerOrgKey);

                var upsertResult = await identifierIndexRepository.UpsertEntryAsync(
                    effectiveType,
                    identifierValue.Trim(),
                    indexEntry,
                    cancellationToken);
                if (upsertResult is { IsFailure: true })
                {
                    instrumentation.StorageOperationFailed(
                        nameof(IIdentifierIndexRepository.UpsertEntryAsync),
                        upsertResult.Error.Description ?? upsertResult.Error.Code);
                }
            }

            var relativeProcessedPath = processedBlob.Uri.AbsolutePath;
            instrumentation.PayloadPromotedToProcessed(
                submissionId,
                identifierType ?? "none",
                identifierValue ?? "unassigned",
                relativeProcessedPath);
            return relativeProcessedPath;
        }
        catch (Exception ex)
        {
            var rollbackTasks = new List<Task>(uploadedBundleBlobs.Count + 1);
            foreach (var uploadedBlob in uploadedBundleBlobs)
            {
                rollbackTasks.Add(SafeDeleteIfExistsAsync(uploadedBlob));
            }

            if (sessionUpdated && originalSessionSnapshot is not null)
            {
                rollbackTasks.Add(SafeRestoreSessionAsync(sessionBlob, originalSessionSnapshot, sessionLeaseId));
            }

            if (rollbackTasks.Count > 0)
            {
                await Task.WhenAll(rollbackTasks);
            }

            if (ex is RequestFailedException rfe && (rfe.Status == 409 || rfe.Status == 412))
            {
                return Error.Conflict(
                    ErrorCodes.SubmissionAlreadyFinalised,
                    new { submissionId, Message = "Submission was already promoted concurrently." });
            }

            instrumentation.StorageOperationFailed(nameof(PromoteToProcessedAsync), ex.Message);
            return Error.Failure(ErrorCodes.StoragePromotionFailed, new { ex.Message });
        }
        finally
        {
            if (sessionLeaseClient is not null && !string.IsNullOrWhiteSpace(sessionLeaseId))
            {
                try
                {
                    await sessionLeaseClient.ReleaseAsync(cancellationToken: CancellationToken.None);
                }
                catch
                {
                    // Best-effort lease release; lease expires automatically in 30s.
                }
            }
        }
    }

    private async Task CopyExistingAuditBlobsToBundleAsync(
        BlobContainerClient payloadContainer,
        BlobContainerClient processedContainer,
        Guid submissionId,
        string bundlePrefix,
        ConcurrentBag<BlobClient> uploadedBundleBlobs,
        CancellationToken cancellationToken)
    {
        var auditPrefix = SubmissionBlobPathResolver.ResolveAuditPrefix(options.Value.AuditBlobPrefixFormat, submissionId);
        var blobs = payloadContainer.GetBlobsAsync(traits: BlobTraits.Metadata, states: BlobStates.None, prefix: auditPrefix, cancellationToken: cancellationToken);
        if (blobs is null)
        {
            return;
        }

        var auditItems = new List<BlobItem>();
        await foreach (var blobItem in blobs)
        {
            if (blobItem.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                auditItems.Add(blobItem);
            }
        }

        if (auditItems.Count == 0)
        {
            return;
        }

        await Parallel.ForEachAsync(
            auditItems,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = 8,
                CancellationToken = cancellationToken
            },
            async (blobItem, ct) =>
            {
                var sourceBlob = payloadContainer.GetBlobClient(blobItem.Name);
                if (sourceBlob is null)
                {
                    return;
                }

                var download = await sourceBlob.DownloadContentAsync(ct);
                if (download?.Value is null)
                {
                    return;
                }

                var fileName = blobItem.Name.StartsWith(auditPrefix, StringComparison.OrdinalIgnoreCase)
                    ? blobItem.Name[auditPrefix.Length..]
                    : Path.GetFileName(blobItem.Name);

                var targetName = SubmissionBlobPathResolver.BuildProcessedAuditBlobName(bundlePrefix, fileName);
                var targetBlob = processedContainer.GetBlobClient(targetName);
                if (targetBlob is null)
                {
                    return;
                }

                var bytes = download.Value.Content.ToArray();
                using var copyStream = new MemoryStream(bytes);
                var uploadOptions = new BlobUploadOptions
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                    Metadata = blobItem.Metadata is { Count: > 0 }
                        ? new Dictionary<string, string>(blobItem.Metadata)
                        : null
                };

                await targetBlob.UploadAsync(copyStream, uploadOptions, ct);
                uploadedBundleBlobs.Add(targetBlob);
            });
    }

    private async Task<(int Count, DateTimeOffset? LastDraftAtUtc)> GetDraftChunkSummaryMetadataOnlyAsync(
        BlobContainerClient container,
        Guid submissionId,
        CancellationToken cancellationToken)
    {
        var prefix = SubmissionBlobPathResolver.ResolveDraftPrefix(options.Value.DraftBlobPrefixFormat, submissionId);
        var blobs = container.GetBlobsAsync(traits: BlobTraits.Metadata, states: BlobStates.None, prefix: prefix, cancellationToken: cancellationToken);
        if (blobs is null)
        {
            return (0, null);
        }

        var count = 0;
        DateTimeOffset? latest = null;
        await foreach (var blobItem in blobs)
        {
            if (!blobItem.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            count++;
            var createdAt = SubmissionBlobPathResolver.TryReadTimestampFromMetadata(blobItem.Metadata, "created_at_utc")
                            ?? blobItem.Properties.CreatedOn
                            ?? blobItem.Properties.LastModified;
            if (createdAt.HasValue && (!latest.HasValue || createdAt.Value > latest.Value))
            {
                latest = createdAt.Value;
            }
        }

        return (count, latest);
    }

    private async Task<List<SubmissionDraftItem>> GetDraftChunkItemsSafeAsync(
        BlobContainerClient container,
        Guid submissionId,
        CancellationToken cancellationToken)
    {
        var prefix = SubmissionBlobPathResolver.ResolveDraftPrefix(options.Value.DraftBlobPrefixFormat, submissionId);
        var blobs = container.GetBlobsAsync(traits: BlobTraits.Metadata, states: BlobStates.None, prefix: prefix, cancellationToken: cancellationToken);
        if (blobs is null)
        {
            return [];
        }

        var blobItems = new List<BlobItem>();
        await foreach (var blobItem in blobs)
        {
            if (blobItem.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                blobItems.Add(blobItem);
            }
        }

        if (blobItems.Count == 0)
        {
            return [];
        }

        var items = new ConcurrentBag<SubmissionDraftItem>();
        await Parallel.ForEachAsync(
            blobItems,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = 8,
                CancellationToken = cancellationToken
            },
            async (blobItem, ct) =>
            {
                var blobClient = container.GetBlobClient(blobItem.Name);
                var download = await blobClient.DownloadContentAsync(ct);
                var content = download.Value.Content.ToString();
                var createdAt = SubmissionBlobPathResolver.TryReadTimestampFromMetadata(blobItem.Metadata, "created_at_utc")
                                ?? blobItem.Properties.CreatedOn
                                ?? blobItem.Properties.LastModified
                                ?? DateTimeOffset.UtcNow;

                items.Add(new SubmissionDraftItem(
                    BlobName: blobItem.Name,
                    CreatedAtUtc: createdAt,
                    PayloadJson: content,
                    SizeBytes: blobItem.Properties.ContentLength ?? Encoding.UTF8.GetByteCount(content)));
            });

        return items
            .OrderBy(i => i.BlobName, StringComparer.Ordinal)
            .ThenBy(i => i.CreatedAtUtc)
            .ToList();
    }

    private static async Task<Response<BlobContentInfo>> UploadSessionBlobAsync(
        BlobClient blobClient,
        SubmissionSession session,
        CancellationToken cancellationToken,
        string? leaseId = null)
    {
        var json = JsonSerializer.Serialize(session);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var metadata = new Dictionary<string, string>
        {
            ["meta_v"] = "2",
            ["submission_id"] = session.SubmissionId.ToString(),
            ["schema_name"] = SanitiseHeaderMetadata(session.SchemaName),
            ["schema_version"] = session.EffectiveSchemaVersion.ToString(CultureInfo.InvariantCulture),
            ["created_at_utc"] = session.CreatedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["is_finalised"] = session.IsFinalised ? "true" : "false"
        };

        if (session.FinalisedAtUtc.HasValue)
        {
            metadata["finalised_at_utc"] = session.FinalisedAtUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        }

        if (!string.IsNullOrWhiteSpace(session.OwnerOrgKey))
        {
            metadata["owner_org_key"] = SanitiseHeaderMetadata(session.OwnerOrgKey);
        }

        if (!string.IsNullOrWhiteSpace(session.IdentifierType))
        {
            metadata["identifier_type"] = SanitiseHeaderMetadata(session.IdentifierType);
        }

        if (!string.IsNullOrWhiteSpace(session.IdentifierValue))
        {
            metadata["identifier_value"] = SanitiseHeaderMetadata(session.IdentifierValue);
        }

        var uploadOptions = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
            Metadata = metadata,
            Conditions = !string.IsNullOrWhiteSpace(leaseId)
                ? new BlobRequestConditions { LeaseId = leaseId }
                : null
        };

        return await blobClient.UploadAsync(stream, uploadOptions, cancellationToken);
    }

    private static string SanitiseHeaderMetadata(string value)
    {
        var trimmed = value.Trim();
        var needsEscape = false;
        foreach (var ch in trimmed)
        {
            if (ch < 0x20 || ch > 0x7E)
            {
                needsEscape = true;
                break;
            }
        }

        return needsEscape ? Uri.EscapeDataString(trimmed) : trimmed;
    }

    private static async Task<Response<BlobContentInfo>> UploadDraftPayloadBlobAsync(
        BlobClient payloadBlob,
        Guid submissionId,
        string rawPayloadJson,
        CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(rawPayloadJson));
        var uploadOptions = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
            Metadata = new Dictionary<string, string>
            {
                ["submission_id"] = submissionId.ToString(),
                ["last_saved_at_utc"] = DateTimeOffset.UtcNow.ToString("O")
            }
        };

        return await payloadBlob.UploadAsync(stream, uploadOptions, cancellationToken);
    }

    private static async Task<Response<BlobContentInfo>> UploadTimestampedDraftChunkAsync(
        BlobClient chunkBlob,
        Guid submissionId,
        DateTimeOffset createdAtUtc,
        string rawPayloadJson,
        CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(rawPayloadJson));
        var metadata = new Dictionary<string, string>
        {
            ["submission_id"] = submissionId.ToString(),
            ["created_at_utc"] = createdAtUtc.ToUniversalTime().ToString("O")
        };

        var uploadOptions = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
            Metadata = metadata,
            Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }
        };

        return await chunkBlob.UploadAsync(stream, uploadOptions, cancellationToken);
    }

    private static async Task RollbackBundleBlobsAsync(IReadOnlyCollection<BlobClient> uploadedBlobs)
    {
        if (uploadedBlobs.Count == 0)
        {
            return;
        }

        await Task.WhenAll(uploadedBlobs.Select(SafeDeleteIfExistsAsync));
    }

    private static async Task RollbackDraftPayloadAsync(
        BlobClient payloadBlob,
        Guid submissionId,
        bool hadExistingDraft,
        string? previousDraftJson)
    {
        try
        {
            if (hadExistingDraft && previousDraftJson is not null)
            {
                await UploadDraftPayloadBlobAsync(payloadBlob, submissionId, previousDraftJson, CancellationToken.None);
            }
            else
            {
                await payloadBlob.DeleteIfExistsAsync(cancellationToken: CancellationToken.None);
            }
        }
        catch
        {
            // Best-effort compensating rollback
        }
    }

    private static async Task SafeRestoreSessionAsync(BlobClient sessionBlob, SubmissionSession originalSession, string? leaseId = null)
    {
        try
        {
            await UploadSessionBlobAsync(sessionBlob, originalSession, CancellationToken.None, leaseId);
        }
        catch
        {
            // Best-effort compensating rollback
        }
    }

    private static async Task SafeDeleteIfExistsAsync(BlobClient blobClient)
    {
        try
        {
            await blobClient.DeleteIfExistsAsync(cancellationToken: CancellationToken.None);
        }
        catch
        {
            // Best-effort compensating rollback
        }
    }
}
