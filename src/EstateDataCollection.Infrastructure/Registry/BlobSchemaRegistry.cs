using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using Json.Schema;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Registry;

public sealed partial class BlobSchemaRegistry(
    BlobServiceClient blobServiceClient,
    IOptions<BlobSchemaRegistryOptions> options,
    IMemoryCache cache,
    BlobSchemaRegistryInstrumentation instrumentation,
    IOdcsContractParser odcsParser,
    IContractDialectRegistry? dialectRegistry = null) : ISchemaRegistry
{
    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;
    private static readonly JsonSchema EmptyCompiledSchema = JsonSchemaCompiler.Compile("{}");
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _schemaLoadLocks = new(StringComparer.Ordinal);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly BlobSchemaRegistryInstrumentation _instrumentation =
        instrumentation ?? throw new ArgumentNullException(nameof(instrumentation));

    public Task<Result<ResolvedSchema>> ResolveActiveSchemaAsync(string schemaName, DateTimeOffset timestamp,
        CancellationToken cancellationToken = default)
    {
        return ResolveActiveSchemaAsync(schemaName, timestamp, groupFilter: null, cancellationToken);
    }

    public async Task<Result<ResolvedSchema>> ResolveActiveSchemaAsync(
        string schemaName,
        DateTimeOffset timestamp,
        string? groupFilter,
        CancellationToken cancellationToken = default)
    {
        var normalisedGroupFilter = string.IsNullOrWhiteSpace(groupFilter)
            ? null
            : ContractGroupNames.Normalise(groupFilter);

        var listResult = await ListSchemasAsync(schemaName, cancellationToken);
        if (listResult.IsFailure)
        {
            return listResult.Error;
        }

        if (listResult.Value.Count > 0)
        {
            var candidates = normalisedGroupFilter is null
                ? listResult.Value
                : listResult.Value
                    .Where(m => string.Equals(
                        ContractGroupNames.Normalise(m.Group),
                        normalisedGroupFilter,
                        StringComparison.OrdinalIgnoreCase))
                    .ToList();

            if (candidates.Count == 0)
            {
                return Error.NotFound(ErrorCodes.SchemaNotFound, new { SchemaName = schemaName, Version = "any" });
            }

            var activeCandidate = candidates
                .Where(m => m.IsActiveAt(timestamp))
                .OrderByDescending(m => m.Version)
                .FirstOrDefault();

            if (activeCandidate is not null)
            {
                return await GetExplicitSchemaAsync(schemaName, activeCandidate.Version, cancellationToken);
            }

            // If schemas exist for this schemaName (in the target group), but none is active at the given timestamp, return SchemaNotActive
            return Error.Validation(ErrorCodes.SchemaNotActive, new { schemaName, Version = candidates.Max(m => m.Version) });
        }

        // Fallback to explicit v1 lookup (which returns SchemaNotFound if v1 does not exist)
        var fallback = await GetExplicitSchemaAsync(schemaName, 1, cancellationToken);
        if (fallback.IsSuccess)
        {
            if (normalisedGroupFilter is not null &&
                !string.Equals(
                    ContractGroupNames.Normalise(fallback.Value.Metadata.Group),
                    normalisedGroupFilter,
                    StringComparison.OrdinalIgnoreCase))
            {
                return Error.NotFound(ErrorCodes.SchemaNotFound, new { schemaName, Version = 1 });
            }

            if (!fallback.Value.Metadata.IsActiveAt(timestamp))
            {
                return Error.Validation(ErrorCodes.SchemaNotActive, new { schemaName, Version = 1 });
            }
        }

        return fallback;
    }

    public async Task<Result<IReadOnlyList<SchemaMetadata>>> ListSchemasAsync(
        string? schemaNameFilter = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var schemasContainer = blobServiceClient.GetBlobContainerClient(options.Value.ContainerName);
            if (!await schemasContainer.ExistsAsync(cancellationToken))
            {
                return Array.Empty<SchemaMetadata>();
            }

            var prefix = string.IsNullOrWhiteSpace(schemaNameFilter) ? null : $"{schemaNameFilter.Trim().Trim('/')}/";
            var discoveredVersions = new Dictionary<(string Name, int Version), (bool HasSchema, bool HasMeta)>();

            await foreach (var item in schemasContainer.GetBlobsAsync(traits: BlobTraits.None, states: BlobStates.None, prefix: prefix, cancellationToken: cancellationToken))
            {
                if (item.Name.EndsWith(".schema.json", StringComparison.OrdinalIgnoreCase))
                {
                    DraftSchemaBlobPathParser.TryParseDraftBlobPathConvention(item.Name, out var sName, out var ver, out _);
                    if (!string.IsNullOrWhiteSpace(sName) && ver is > 0)
                    {
                        var key = (sName, ver.Value);
                        discoveredVersions.TryGetValue(key, out var existing);
                        discoveredVersions[key] = (true, existing.HasMeta);
                    }
                }
                else if (item.Name.EndsWith(".meta.json", StringComparison.OrdinalIgnoreCase))
                {
                    var withoutMeta = item.Name[..^".meta.json".Length] + ".schema.json";
                    DraftSchemaBlobPathParser.TryParseDraftBlobPathConvention(withoutMeta, out var sName, out var ver, out _);
                    if (!string.IsNullOrWhiteSpace(sName) && ver is > 0)
                    {
                        var key = (sName, ver.Value);
                        discoveredVersions.TryGetValue(key, out var existing);
                        discoveredVersions[key] = (existing.HasSchema, true);
                    }
                }
            }

            var filteredVersions = discoveredVersions
                .Where(kv => (kv.Value.HasSchema || kv.Value.HasMeta) &&
                             (string.IsNullOrWhiteSpace(schemaNameFilter) ||
                              string.Equals(kv.Key.Name, schemaNameFilter, StringComparison.OrdinalIgnoreCase)))
                .Select(kv => kv.Key)
                .ToList();

            var loaded = new ConcurrentBag<SchemaMetadata>();
            await Parallel.ForEachAsync(
                filteredVersions,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = 8,
                    CancellationToken = cancellationToken
                },
                async (versionKey, ct) =>
                {
                    var explicitResult = await GetExplicitSchemaAsync(versionKey.Name, versionKey.Version, ct);
                    if (explicitResult.IsSuccess)
                    {
                        loaded.Add(explicitResult.Value.Metadata);
                    }
                });

            var results = loaded
                .OrderBy(m => m.Name, StringComparer.Ordinal)
                .ThenBy(m => m.Version)
                .ToList();

            return results;
        }
        catch (Exception ex)
        {
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    public async Task<Result> UpdateSchemaMetadataAsync(
        SchemaMetadata metadata,
        CancellationToken cancellationToken = default)
    {
        var nameCheck = SchemaNameValidator.Validate(metadata.Name);
        if (nameCheck.IsFailure)
        {
            return nameCheck.Error;
        }

        var namespacing = new { schemaName = metadata.Name, version = metadata.Version };
        var schemasContainer = blobServiceClient.GetBlobContainerClient(options.Value.ContainerName);
        var metaBlob = schemasContainer.GetBlobClient(options.Value.MetaBlobDirectory.FormatWith(namespacing));

        string? previousMetaSnapshot = null;
        ETag? existingETag = null;
        var updatedMetaUploaded = false;

        try
        {
            if (await metaBlob.ExistsAsync(cancellationToken))
            {
                var existingDownload = await metaBlob.DownloadContentAsync(cancellationToken);
                previousMetaSnapshot = existingDownload.Value.Content.ToString();
                existingETag = existingDownload.Value.Details.ETag;
            }

            var metaJson = JsonSerializer.Serialize(metadata, IndentedJsonOptions);
            using var metaStream = new MemoryStream(Encoding.UTF8.GetBytes(metaJson));
            var uploadOpts = new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
                Conditions = existingETag.HasValue && existingETag.Value != default
                    ? new BlobRequestConditions { IfMatch = existingETag.Value }
                    : null
            };
            await metaBlob.UploadAsync(metaStream, uploadOpts, cancellationToken);
            updatedMetaUploaded = true;

            cache.Remove(options.Value.CacheKey.FormatWith(namespacing));
            instrumentation.SchemaSavedToBlob(metadata.Name, metadata.Version);

            return Result.Success();
        }
        catch (RequestFailedException ex) when (ex.Status == 412)
        {
            return Error.Conflict(
                ErrorCodes.SchemaAlreadyExists,
                new { SchemaName = metadata.Name, metadata.Version, Message = "Schema metadata was modified concurrently. Please retry." });
        }
        catch (Exception ex)
        {
            if (updatedMetaUploaded && previousMetaSnapshot is not null)
            {
                try
                {
                    using var restoreStream = new MemoryStream(Encoding.UTF8.GetBytes(previousMetaSnapshot));
                    await metaBlob.UploadAsync(restoreStream, new BlobUploadOptions
                    {
                        HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" }
                    }, CancellationToken.None);
                }
                catch (Exception rollbackEx)
                {
                    instrumentation.SchemaSaveToBlobRollbackFailed(metadata.Name, metadata.Version, rollbackEx.Message);
                }
            }

            instrumentation.SchemaSaveToBlobFailed(metadata.Name, metadata.Version, ex.Message);
            return Error.Failure(ErrorCodes.SchemaPersistFailed, new { ex.Message });
        }
    }

    public async Task<Result<ResolvedSchema>> GetExplicitSchemaAsync(string schemaName, int version, CancellationToken cancellationToken = default)
    {
        if (!SchemaNameValidator.IsValid(schemaName))
        {
            return Error.Validation(
                ErrorCodes.SchemaInvalidSchedule,
                $"Invalid schema name '{schemaName}'.");
        }

        var namespacing = new { schemaName, version };
        var key = options.Value.CacheKey.FormatWith(namespacing);

        if (cache.TryGetValue(key, out ResolvedSchema? cached) && cached is not null)
        {
            instrumentation.SchemaCacheHit(schemaName, version);
            return cached with { Metadata = cached.Metadata.Clone() };
        }

        var loadLock = _schemaLoadLocks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        await loadLock.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue(key, out cached) && cached is not null)
            {
                instrumentation.SchemaCacheHit(schemaName, version);
                return cached with { Metadata = cached.Metadata.Clone() };
            }

            instrumentation.SchemaCacheMiss(schemaName, version);

            var schemasContainer = blobServiceClient.GetBlobContainerClient(options.Value.ContainerName);

            var schemaBlob = schemasContainer.GetBlobClient(options.Value.SchemaBlobDirectory.FormatWith(namespacing));
            var metaBlob = schemasContainer.GetBlobClient(options.Value.MetaBlobDirectory.FormatWith(namespacing));

            var schemaExistsTask = schemaBlob.ExistsAsync(cancellationToken);
            var metaExistsTask = metaBlob.ExistsAsync(cancellationToken);
            await Task.WhenAll(schemaExistsTask, metaExistsTask);

            var schemaExists = schemaExistsTask.Result.Value;
            var metaExists = metaExistsTask.Result.Value;

            if (!schemaExists && !metaExists)
            {
                instrumentation.SchemaBlobNotFound(schemaName, version);
                return Error.NotFound(ErrorCodes.SchemaNotFound, new { schemaName, version });
            }

            // Fetch all independent schema artefacts in parallel (cuts ~16 sequential RTs down to ~2 parallel waves).
            var rulesBlob = schemasContainer.GetBlobClient(options.Value.RulesBlobDirectory.FormatWith(namespacing));
            var odcsBlob = schemasContainer.GetBlobClient(options.Value.OdcsBlobDirectory.FormatWith(namespacing));
            var refDataBlob = schemasContainer.GetBlobClient(options.Value.ReferenceDataBlobDirectory.FormatWith(namespacing));

            var schemaTextTask = schemaExists
                ? DownloadBlobTextAsync(schemaBlob, cancellationToken)
                : Task.FromResult<string?>(string.Empty);
            var metaTextTask = metaExists
                ? DownloadBlobTextAsync(metaBlob, cancellationToken)
                : Task.FromResult<string?>(null);
            var rulesTextTask = TryDownloadIfExistsAsync(rulesBlob, cancellationToken);
            var odcsTextTask = TryDownloadIfExistsAsync(odcsBlob, cancellationToken);
            var refDataTextTask = TryDownloadIfExistsAsync(refDataBlob, cancellationToken);
            var validFixturesTask = TryLoadFixturesAsync(
                schemasContainer,
                options.Value.ValidFixturesBlobDirectory.FormatWith(namespacing),
                consumedBlobs: null,
                cancellationToken);
            var invalidFixturesTask = TryLoadFixturesAsync(
                schemasContainer,
                options.Value.InvalidFixturesBlobDirectory.FormatWith(namespacing),
                consumedBlobs: null,
                cancellationToken);
            var errorReportTask = TryLoadErrorReportAsync(
                schemasContainer,
                options.Value.ErrorBlobDirectory.FormatWith(namespacing),
                cancellationToken);

            await Task.WhenAll(
                schemaTextTask,
                metaTextTask,
                rulesTextTask,
                odcsTextTask,
                refDataTextTask,
                validFixturesTask,
                invalidFixturesTask,
                errorReportTask);

            var schemaJson = schemaTextTask.Result ?? string.Empty;
            var compiledSchema = CompileSchemaSafe(schemaJson);

            SchemaMetadata metadata;
            if (metaExists && !string.IsNullOrWhiteSpace(metaTextTask.Result))
            {
                metadata = JsonSerializer.Deserialize<SchemaMetadata>(metaTextTask.Result, JsonOptions)!;
            }
            else
            {
                // Never default to Active when no .meta.json sidecar exists;
                // keep the schema in Validated (unscheduled) state until explicitly scheduled via Admin API.
                metadata = SchemaMetadata.CreateDraft(schemaName, version, schemaJson);
                metadata.MarkValidated();
            }

            var rawRulesJson = rulesTextTask.Result;
            var rules = rawRulesJson is not null ? TryDeserializeRules(rawRulesJson) : null;

            DialectAttachmentBag? dialectAttachments = null;

            var rawOdcs = odcsTextTask.Result;
            if (rawOdcs is not null)
            {
                var parsedOdcs = odcsParser.Parse(rawOdcs);
                if (parsedOdcs.IsSuccess)
                {
                    dialectAttachments = parsedOdcs.Value.DialectAttachments;
                }
                else
                {
                    var errMsg = parsedOdcs.Error.Description ?? parsedOdcs.Error.Code;
                    instrumentation.SchemaDialectReloadFailed(schemaName, version, "odcs.yaml", errMsg);
                    return Error.Failure(ErrorCodes.StorageReadFailed, new { Message = $"Failed to reload persisted ODCS contract for '{schemaName}' v{version}: {errMsg}" });
                }
            }

            var rawRefData = refDataTextTask.Result;
            if (rawRefData is not null)
            {
                var parsedRefData = odcsParser.ParseReferenceData(rawRefData);
                if (parsedRefData.IsSuccess)
                {
                    dialectAttachments = _dialectRegistry.MergeCompanionAttachments(dialectAttachments, parsedRefData.Value);
                }
                else
                {
                    var errMsg = parsedRefData.Error.Description ?? parsedRefData.Error.Code;
                    instrumentation.SchemaDialectReloadFailed(schemaName, version, "reference-data.yaml", errMsg);
                    return Error.Failure(ErrorCodes.StorageReadFailed, new { Message = $"Failed to reload persisted reference-data YAML for '{schemaName}' v{version}: {errMsg}" });
                }
            }

            var resolved = new ResolvedSchema(
                metadata,
                compiledSchema,
                rules,
                rawRulesJson,
                validFixturesTask.Result,
                invalidFixturesTask.Result,
                errorReportTask.Result)
            {
                DialectAttachments = dialectAttachments
            };
            cache.Set(key, resolved, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15),
                Size = 1
            });
            instrumentation.SchemaLoadedFromBlob(schemaName, version);

            return resolved with { Metadata = metadata.Clone() };
        }
        finally
        {
            loadLock.Release();
        }
    }

    private static async Task<string?> DownloadBlobTextAsync(BlobClient blob, CancellationToken cancellationToken)
    {
        var response = await blob.DownloadContentAsync(cancellationToken);
        return response?.Value?.Content.ToString();
    }

    private static async Task<string?> TryDownloadIfExistsAsync(BlobClient blob, CancellationToken cancellationToken)
    {
        var exists = await blob.ExistsAsync(cancellationToken);
        if (exists?.Value != true)
        {
            return null;
        }

        return await DownloadBlobTextAsync(blob, cancellationToken);
    }

    public async Task<Result<bool>> ExistsAsync(string schemaName, int version, CancellationToken cancellationToken = default)
    {
        var namespacing = new { schemaName, version };
        var key = options.Value.CacheKey.FormatWith(namespacing);

        if (cache.TryGetValue(key, out _))
        {
            return true;
        }

        var schemasContainer = blobServiceClient.GetBlobContainerClient(options.Value.ContainerName);
        var schemaBlob = schemasContainer.GetBlobClient(options.Value.SchemaBlobDirectory.FormatWith(namespacing));
        if ((await schemaBlob.ExistsAsync(cancellationToken)).Value)
        {
            return true;
        }

        var metaBlob = schemasContainer.GetBlobClient(options.Value.MetaBlobDirectory.FormatWith(namespacing));
        return (await metaBlob.ExistsAsync(cancellationToken)).Value;
    }

    public Task<Result> SaveSchemaAsync(SchemaMetadata metadata, CancellationToken cancellationToken = default)
    {
        return SaveSchemaAsync(metadata, null, null, null, null, cancellationToken);
    }

    public Task<Result> SaveSchemaAsync(
        SchemaMetadata metadata,
        string? rawRulesJson,
        string? rawOdcsYaml = null,
        CancellationToken cancellationToken = default)
    {
        return SaveSchemaAsync(metadata, rawRulesJson, rawOdcsYaml, null, null, cancellationToken);
    }

    public async Task<Result> SaveSchemaAsync(
        SchemaMetadata metadata,
        string? rawRulesJson,
        string? rawOdcsYaml,
        IReadOnlyList<string>? sampleValidFixtures,
        IReadOnlyList<string>? sampleInvalidFixtures,
        CancellationToken cancellationToken = default)
    {
        var nameCheck = SchemaNameValidator.Validate(metadata.Name);
        if (nameCheck.IsFailure)
        {
            return nameCheck.Error;
        }

        var namespacing = new { schemaName = metadata.Name, version = metadata.Version };
        var schemasContainer = blobServiceClient.GetBlobContainerClient(options.Value.ContainerName);

        var schemaBlob = schemasContainer.GetBlobClient(options.Value.SchemaBlobDirectory.FormatWith(namespacing));
        var metaBlob = schemasContainer.GetBlobClient(options.Value.MetaBlobDirectory.FormatWith(namespacing));
        var rulesBlob = schemasContainer.GetBlobClient(options.Value.RulesBlobDirectory.FormatWith(namespacing));
        var odcsBlob = schemasContainer.GetBlobClient(options.Value.OdcsBlobDirectory.FormatWith(namespacing));
        var validFixturesBlob = schemasContainer.GetBlobClient(options.Value.ValidFixturesBlobDirectory.FormatWith(namespacing));
        var invalidFixturesBlob = schemasContainer.GetBlobClient(options.Value.InvalidFixturesBlobDirectory.FormatWith(namespacing));

        var uploadedBlobs = new List<BlobClient>(6);

        try
        {
            // Enforce optimistic create-only guard (IfNoneMatch = *) on .meta.json so concurrent
            // writers cannot overwrite an immutable schema version or deleted tombstone.
            var metaJson = JsonSerializer.Serialize(metadata, IndentedJsonOptions);
            await UploadTextBlobAsync(metaBlob, metaJson, "application/json", uploadedBlobs, cancellationToken, ifNoneMatchAll: true);

            if (!string.IsNullOrWhiteSpace(rawRulesJson))
            {
                await UploadTextBlobAsync(rulesBlob, rawRulesJson, "application/json", uploadedBlobs, cancellationToken);
            }

            if (!string.IsNullOrWhiteSpace(rawOdcsYaml))
            {
                await UploadTextBlobAsync(odcsBlob, rawOdcsYaml, "application/x-yaml", uploadedBlobs, cancellationToken);
            }

            if (sampleValidFixtures is { Count: > 0 })
            {
                var validJson = DraftSchemaBlobPathParser.SerialiseFixturesArray(sampleValidFixtures);
                await UploadTextBlobAsync(validFixturesBlob, validJson, "application/json", uploadedBlobs, cancellationToken);
            }

            if (sampleInvalidFixtures is { Count: > 0 })
            {
                var invalidJson = DraftSchemaBlobPathParser.SerialiseFixturesArray(sampleInvalidFixtures);
                await UploadTextBlobAsync(invalidFixturesBlob, invalidJson, "application/json", uploadedBlobs, cancellationToken);
            }

            if (!string.IsNullOrWhiteSpace(metadata.RawJsonSchema))
            {
                await UploadTextBlobAsync(schemaBlob, metadata.RawJsonSchema, "application/schema+json", uploadedBlobs, cancellationToken);
            }

            cache.Remove(options.Value.CacheKey.FormatWith(namespacing));
            instrumentation.SchemaSavedToBlob(metadata.Name, metadata.Version);

            return Result.Success();
        }
        catch (RequestFailedException ex) when (ex.Status == 409 || ex.Status == 412)
        {
            return Error.Conflict(ErrorCodes.SchemaAlreadyExists, new { SchemaName = metadata.Name, metadata.Version });
        }
        catch (Exception ex)
        {
            try
            {
                foreach (var blob in uploadedBlobs)
                {
                    await blob.DeleteIfExistsAsync(cancellationToken: CancellationToken.None);
                }
            }
            catch (Exception rollbackException)
            {
                instrumentation.SchemaSaveToBlobRollbackFailed(metadata.Name, metadata.Version, rollbackException.Message);
            }

            instrumentation.SchemaSaveToBlobFailed(metadata.Name, metadata.Version, ex.Message);
            return Error.Failure(ErrorCodes.SchemaPersistFailed, new { ex.Message });
        }
    }

    public async Task<Result> SaveReferenceDataAsync(
        string schemaName,
        int version,
        string rawReferenceDataYaml,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawReferenceDataYaml))
        {
            return Result.Success();
        }

        var nameCheck = SchemaNameValidator.Validate(schemaName);
        if (nameCheck.IsFailure)
        {
            return nameCheck.Error;
        }

        var namespacing = new { schemaName, version };
        var schemasContainer = blobServiceClient.GetBlobContainerClient(options.Value.ContainerName);
        var refDataBlob = schemasContainer.GetBlobClient(options.Value.ReferenceDataBlobDirectory.FormatWith(namespacing));

        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(rawReferenceDataYaml));
            await refDataBlob.UploadAsync(stream, new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/x-yaml" }
            }, cancellationToken);

            cache.Remove(options.Value.CacheKey.FormatWith(namespacing));
            return Result.Success();
        }
        catch (Exception ex)
        {
            instrumentation.SchemaSaveToBlobFailed(schemaName, version, ex.Message);
            return Error.Failure(ErrorCodes.SchemaPersistFailed, new { ex.Message });
        }
    }

    public async Task<Result<SchemaMetadata>> DeleteSchemaVersionAsync(
        string schemaName,
        int version,
        CancellationToken cancellationToken = default)
    {
        var existingResult = await GetExplicitSchemaAsync(schemaName, version, cancellationToken);
        if (existingResult.IsFailure)
        {
            return existingResult.Error;
        }

        var metadata = existingResult.Value.Metadata;
        metadata.MarkDeleted();

        var metaSave = await UpdateSchemaMetadataAsync(metadata, cancellationToken);
        if (metaSave.IsFailure)
        {
            return metaSave.Error;
        }

        var namespacing = new { schemaName = metadata.Name, version = metadata.Version };
        var schemasContainer = blobServiceClient.GetBlobContainerClient(options.Value.ContainerName);

        // Delete contract & fixture blobs while strictly retaining .meta.json and .error.json as tombstones
        var blobsToDelete = new[]
        {
            options.Value.SchemaBlobDirectory.FormatWith(namespacing),
            options.Value.RulesBlobDirectory.FormatWith(namespacing),
            options.Value.OdcsBlobDirectory.FormatWith(namespacing),
            options.Value.ReferenceDataBlobDirectory.FormatWith(namespacing),
            options.Value.ValidFixturesBlobDirectory.FormatWith(namespacing),
            options.Value.InvalidFixturesBlobDirectory.FormatWith(namespacing)
        };

        foreach (var path in blobsToDelete.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            await schemasContainer.GetBlobClient(path).DeleteIfExistsAsync(cancellationToken: cancellationToken);
        }

        cache.Remove(options.Value.CacheKey.FormatWith(namespacing));
        instrumentation.SchemaVersionDeleted(metadata.Name, metadata.Version);
        return metadata;
    }

    private static async Task UploadTextBlobAsync(
        BlobClient blob,
        string content,
        string contentType,
        List<BlobClient> uploadedBlobs,
        CancellationToken cancellationToken,
        bool ifNoneMatchAll = false)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        var response = await blob.UploadAsync(stream, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType },
            Conditions = ifNoneMatchAll ? new BlobRequestConditions { IfNoneMatch = ETag.All } : null
        }, cancellationToken);

        if (response?.HasValue != false)
        {
            uploadedBlobs.Add(blob);
        }
    }

    private static JsonSchema CompileSchemaSafe(string schemaJson)
    {
        if (string.IsNullOrWhiteSpace(schemaJson))
        {
            return EmptyCompiledSchema;
        }

        try
        {
            return JsonSchemaCompiler.Compile(schemaJson);
        }
        catch
        {
            return EmptyCompiledSchema;
        }
    }

    private static IReadOnlyList<BusinessRule>? TryDeserializeRules(string rawRulesJson)
    {
        try
        {
            return JsonSerializer.Deserialize<List<BusinessRule>>(rawRulesJson, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}
