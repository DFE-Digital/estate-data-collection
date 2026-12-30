using System.Text.Json.Nodes;
using Azure.Storage.Blobs;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Infrastructure.Persistence;
using EstateDataCollection.Infrastructure.Registry;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using YamlDotNet.Serialization;

namespace EstateDataCollection.Infrastructure.Workflow.ReferenceData;

public sealed class BlobReferenceDataProvider(
    BlobServiceClient blobServiceClient,
    IMemoryCache memoryCache,
    IOptions<BlobSubmissionRepositoryOptions> repoOptions,
    IOptions<ValidationOptions> validationOptions
) : IReferenceDataProvider
{
    private static readonly IDeserializer YamlDeserializer = new DeserializerBuilder()
        .WithAttemptingUnquotedStringTypeDeserialization()
        .WithMaximumRecursion(BoundedYamlParser.DefaultMaxDepth)
        .Build();
    private static readonly ISerializer YamlJsonSerializer = new SerializerBuilder().JsonCompatible().Build();

    private readonly ValidationOptions _validationOptions =
        (validationOptions ?? throw new ArgumentNullException(nameof(validationOptions))).Value;

    public async Task<Result<IReadOnlyDictionary<string, JsonNode?>>> GetReferenceDatasetsAsync(
        SchemaMetadata metadata,
        CancellationToken cancellationToken = default)
    {
        var cacheSeconds = _validationOptions.ReferenceDataCacheSeconds;
        var cacheKey = $"refdata:{metadata.Name.ToLowerInvariant()}:v{metadata.Version}";

        if (cacheSeconds > 0 && memoryCache.TryGetValue<IReadOnlyDictionary<string, JsonNode?>>(cacheKey, out var cached) && cached is not null)
        {
            return Result<IReadOnlyDictionary<string, JsonNode?>>.Success(cached);
        }

        try
        {
            var datasets = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);

            // 1. Optional local filesystem datasets (used in local dev, verification, or bundled seed data)
            if (!string.IsNullOrWhiteSpace(_validationOptions.ReferenceDataLocalPath) &&
                Directory.Exists(_validationOptions.ReferenceDataLocalPath))
            {
                await LoadFromLocalDirectoryAsync(_validationOptions.ReferenceDataLocalPath, metadata, datasets, cancellationToken);
            }

            // 2. Blob storage container datasets (overlaying local if both exist)
            var containerName = repoOptions.Value.ReferenceDataContainerName;
            if (!string.IsNullOrWhiteSpace(containerName))
            {
                var container = blobServiceClient.GetBlobContainerClient(containerName);
                if ((await container.ExistsAsync(cancellationToken)).Value)
                {
                    await LoadFromBlobContainerAsync(container, metadata, datasets, cancellationToken);
                }
            }

            IReadOnlyDictionary<string, JsonNode?> readOnly = datasets;
            if (cacheSeconds > 0)
            {
                memoryCache.Set(cacheKey, readOnly, new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(cacheSeconds),
                    Size = 1
                });
            }

            return Result<IReadOnlyDictionary<string, JsonNode?>>.Success(readOnly);
        }
        catch (Exception ex)
        {
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    private static async Task LoadFromLocalDirectoryAsync(
        string rootDir,
        SchemaMetadata metadata,
        Dictionary<string, JsonNode?> target,
        CancellationToken ct)
    {
        var canonicalRoot = Path.GetFullPath(rootDir);
        var rootWithSep = canonicalRoot.EndsWith(Path.DirectorySeparatorChar)
            ? canonicalRoot
            : canonicalRoot + Path.DirectorySeparatorChar;

        bool IsContainedUnderRoot(string candidatePath)
        {
            var full = Path.GetFullPath(candidatePath);
            return string.Equals(full, canonicalRoot, StringComparison.OrdinalIgnoreCase) ||
                   full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
        }

        var candidates = new List<string> { canonicalRoot };
        if (SchemaNameValidator.IsValid(metadata.Name))
        {
            var schemaDir = Path.Combine(canonicalRoot, metadata.Name);
            if (IsContainedUnderRoot(schemaDir) && Directory.Exists(schemaDir))
            {
                candidates.Add(schemaDir);
                var versionDir = Path.Combine(schemaDir, $"v{metadata.Version}");
                if (IsContainedUnderRoot(versionDir) && Directory.Exists(versionDir))
                {
                    candidates.Add(versionDir);
                }
            }

            var versionedFlatDir = Path.Combine(canonicalRoot, $"{metadata.Name}-v{metadata.Version}");
            if (IsContainedUnderRoot(versionedFlatDir) && Directory.Exists(versionedFlatDir))
            {
                candidates.Add(versionedFlatDir);
            }
        }

        foreach (var dir in candidates)
        {
            var files = Directory.GetFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                .Where(IsSupportedReferenceFile)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                var content = await File.ReadAllTextAsync(file, ct);
                var parsed = ParseDatasetNode(file, content);
                var datasetName = Path.GetFileNameWithoutExtension(file);
                RegisterDatasetKeys(target, datasetName, parsed);
            }
        }
    }

    private static async Task LoadFromBlobContainerAsync(
        BlobContainerClient container,
        SchemaMetadata metadata,
        Dictionary<string, JsonNode?> target,
        CancellationToken ct)
    {
        var schemaPrefix = $"{metadata.Name}/";
        var schemaVersionPrefix = $"{metadata.Name}/v{metadata.Version}/";
        var schemaDashVersionPrefix = $"{metadata.Name}-v{metadata.Version}/";

        var matchedBlobs = new List<(int Priority, string BlobName, string DatasetName)>();

        await foreach (var item in container.GetBlobsAsync(cancellationToken: ct))
        {
            if (!IsSupportedReferenceFile(item.Name))
            {
                continue;
            }

            if (!item.Name.Contains('/'))
            {
                matchedBlobs.Add((0, item.Name, Path.GetFileNameWithoutExtension(item.Name)));
            }
            else if (item.Name.StartsWith(schemaVersionPrefix, StringComparison.OrdinalIgnoreCase))
            {
                matchedBlobs.Add((3, item.Name, Path.GetFileNameWithoutExtension(item.Name)));
            }
            else if (item.Name.StartsWith(schemaDashVersionPrefix, StringComparison.OrdinalIgnoreCase))
            {
                matchedBlobs.Add((2, item.Name, Path.GetFileNameWithoutExtension(item.Name)));
            }
            else if (item.Name.StartsWith(schemaPrefix, StringComparison.OrdinalIgnoreCase) &&
                     item.Name.IndexOf('/', schemaPrefix.Length) < 0)
            {
                matchedBlobs.Add((1, item.Name, Path.GetFileNameWithoutExtension(item.Name)));
            }
        }

        foreach (var entry in matchedBlobs.OrderBy(b => b.Priority).ThenBy(b => b.BlobName, StringComparer.OrdinalIgnoreCase))
        {
            var client = container.GetBlobClient(entry.BlobName);
            var dl = await client.DownloadContentAsync(ct);
            var parsed = ParseDatasetNode(entry.BlobName, dl.Value.Content.ToString());
            RegisterDatasetKeys(target, entry.DatasetName, parsed);
        }
    }

    private static bool IsSupportedReferenceFile(string path) =>
        path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase);

    private static JsonNode? ParseDatasetNode(string fileName, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        if (fileName.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
        {
            var json = BoundedYamlParser.DeserializeToJsonString(
                content,
                YamlDeserializer,
                YamlJsonSerializer);
            if (json is null)
            {
                return null;
            }

            return JsonNode.Parse(json);
        }

        return JsonNode.Parse(content);
    }

    private static void RegisterDatasetKeys(Dictionary<string, JsonNode?> target, string rawDatasetName, JsonNode? node)
    {
        if (string.IsNullOrWhiteSpace(rawDatasetName))
        {
            return;
        }

        var trimmed = rawDatasetName.Trim();
        target[trimmed] = node;

        var underscoreName = trimmed.Replace('-', '_');
        if (!string.Equals(underscoreName, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            target[underscoreName] = node?.DeepClone();
        }
    }
}
