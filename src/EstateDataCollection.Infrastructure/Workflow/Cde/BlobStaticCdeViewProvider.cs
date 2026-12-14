using Azure.Storage.Blobs;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Models.Data;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Workflow.Cde;

/// <summary>
/// Static tabular <see cref="ICdeViewProvider"/> backed by Azure Blob Storage (and optional local path)
/// for experimenting with CDE views ahead of Databricks connector integration (ADR 0030).
/// Resolves <c>.csv</c> tables first (primary format mirroring tabular CDE views), followed by
/// <c>.ndjson</c>, <c>.jsonl</c>, and <c>.json</c>.
/// </summary>
public sealed class BlobStaticCdeViewProvider(
    BlobServiceClient blobServiceClient,
    IOptions<CdeViewOptions> options
) : ICdeViewProvider
{
    private static readonly string[] ExtensionPriority = [".csv", ".ndjson", ".jsonl", ".json"];
    private readonly CdeViewOptions _options = options.Value;

    public async Task<Result<CdeViewResponse>> QueryViewAsync(
        CdeViewQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.ViewAddress))
        {
            return CdeViewResponse.Empty("(unspecified)", message: WorkflowMessages.CdeViewAddressEmpty);
        }

        var candidates = BuildCandidateRelativePaths(request.ViewAddress);

        try
        {
            // 1. Check Blob Storage container first
            if (!string.IsNullOrWhiteSpace(_options.ContainerName))
            {
                var container = blobServiceClient.GetBlobContainerClient(_options.ContainerName);
                if ((await container.ExistsAsync(cancellationToken)).Value)
                {
                    foreach (var candidate in candidates)
                    {
                        var blob = container.GetBlobClient(candidate);
                        if ((await blob.ExistsAsync(cancellationToken)).Value)
                        {
                            var dataset = await CreateDatasetAsync(
                                candidate,
                                async ct => await blob.OpenReadAsync(cancellationToken: ct),
                                request.ResolvedFilters,
                                request.ColumnMapping,
                                cancellationToken);

                            return CdeViewResponse.Found(request.ViewAddress, dataset);
                        }
                    }
                }
            }

            // 2. Fallback to optional local filesystem directory (for local dev / offline experiments)
            if (!string.IsNullOrWhiteSpace(_options.LocalPath) && Directory.Exists(_options.LocalPath))
            {
                var rootFullPath = Path.GetFullPath(_options.LocalPath);
                foreach (var candidate in candidates)
                {
                    var localPath = Path.GetFullPath(Path.Combine(rootFullPath, candidate.Replace('/', Path.DirectorySeparatorChar)));
                    if (!localPath.StartsWith(rootFullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (File.Exists(localPath))
                    {
                        var capturedPath = localPath;
                        var dataset = await CreateDatasetAsync(
                            candidate,
                            _ => Task.FromResult<Stream>(File.OpenRead(capturedPath)),
                            request.ResolvedFilters,
                            request.ColumnMapping,
                            cancellationToken);

                        return CdeViewResponse.Found(request.ViewAddress, dataset);
                    }
                }
            }

            return CdeViewResponse.Empty(
                request.ViewAddress,
                message: WorkflowMessages.CdeViewNotFoundInStaticStore(request.ViewAddress, _options.ContainerName));
        }
        catch (Exception ex)
        {
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    internal static IReadOnlyList<string> BuildCandidateRelativePaths(string viewAddress)
    {
        var normalised = viewAddress.Trim().Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(normalised) || normalised.Contains("..", StringComparison.Ordinal))
        {
            return [];
        }

        // If caller explicitly supplied a supported file extension, use that exact relative path
        var ext = Path.GetExtension(normalised);
        if (ExtensionPriority.Contains(ext, StringComparer.OrdinalIgnoreCase))
        {
            return [normalised];
        }

        var candidates = new List<string>();
        var basePaths = new List<string> { normalised };

        // Support dotted view addresses like "cde.gold.estate_sites" -> "cde/gold/estate_sites"
        if (normalised.Contains('.', StringComparison.Ordinal))
        {
            var slashed = normalised.Replace('.', '/');
            if (!string.Equals(slashed, normalised, StringComparison.OrdinalIgnoreCase))
            {
                basePaths.Add(slashed);
            }
        }

        foreach (var basePath in basePaths)
        {
            foreach (var candidateExt in ExtensionPriority)
            {
                candidates.Add($"{basePath}{candidateExt}");
            }
        }

        return candidates;
    }

    private static async Task<ICdeDataset> CreateDatasetAsync(
        string resolvedPath,
        Func<CancellationToken, Task<Stream>> streamFactory,
        IReadOnlyDictionary<string, string>? filters,
        IReadOnlyDictionary<string, string>? columnMapping,
        CancellationToken cancellationToken)
    {
        var ext = Path.GetExtension(resolvedPath).ToLowerInvariant();
        return ext switch
        {
            ".csv" => await DelimitedCsvCdeDataset.CreateAsync(streamFactory, filters, columnMapping, cancellationToken),
            ".ndjson" or ".jsonl" => new JsonCdeDataset(streamFactory, isNdjson: true, filters, columnMapping),
            ".json" => new JsonCdeDataset(streamFactory, isNdjson: false, filters, columnMapping),
            _ => await DelimitedCsvCdeDataset.CreateAsync(streamFactory, filters, columnMapping, cancellationToken)
        };
    }
}
