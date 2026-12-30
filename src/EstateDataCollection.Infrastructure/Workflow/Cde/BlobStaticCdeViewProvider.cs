using Azure;
using Azure.Storage.Blobs;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Models.Cde;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Caching.Memory;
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
    IOptions<CdeViewOptions> options,
    IMemoryCache cache
) : ICdeViewProvider, ICdeViewConnector
{
    public const string ConnectorId = "blob-static";

    private static readonly string[] ExtensionPriority = [".csv", ".ndjson", ".jsonl", ".json"];
    private readonly CdeViewOptions _options = options.Value;
    private readonly IMemoryCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));

    public string ConnectorName => ConnectorId;

    public int Priority => 100;

    public bool CanHandle(CdeViewQueryRequest request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.ViewAddress))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(request.Connector))
        {
            return string.Equals(request.Connector.Trim(), ConnectorId, StringComparison.OrdinalIgnoreCase);
        }

        var separatorIndex = request.ViewAddress.IndexOf("://", StringComparison.Ordinal);
        if (separatorIndex > 0)
        {
            var scheme = request.ViewAddress[..separatorIndex].Trim();
            return string.Equals(scheme, ConnectorId, StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    public async Task<Result<CdeViewResponse>> QueryViewAsync(
        CdeViewQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var effectiveAddress = StripSchemePrefix(request.ViewAddress);
        if (string.IsNullOrWhiteSpace(effectiveAddress))
        {
            return CdeViewResponse.Empty("(unspecified)", message: WorkflowMessages.CdeViewAddressEmpty);
        }

        var effectiveRequest = ReferenceEquals(effectiveAddress, request.ViewAddress)
            ? request
            : request with { ViewAddress = effectiveAddress };

        var candidates = BuildCandidateRelativePaths(effectiveRequest.ViewAddress);
        var cacheKey = BuildCacheKey(effectiveRequest.ViewAddress);
        var ttlSeconds = effectiveRequest.CacheSeconds ?? _options.DefaultCacheSeconds;

        try
        {
            if (ttlSeconds > 0 &&
                _cache.TryGetValue(cacheKey, out ResolvedStaticView? cachedView) &&
                cachedView is not null)
            {
                try
                {
                    return await CreateFoundResponseAsync(cachedView, effectiveRequest, cacheKey, cancellationToken);
                }
                catch (Exception ex) when (IsMissingResourceException(ex))
                {
                    _cache.Remove(cacheKey);
                }
            }

            var loadLock = _viewLoadLocks.GetOrAdd(cacheKey, static _ => new SemaphoreSlim(1, 1));
            await loadLock.WaitAsync(cancellationToken);
            ResolvedStaticView? resolvedView;
            try
            {
                if (ttlSeconds > 0 &&
                    _cache.TryGetValue(cacheKey, out cachedView) &&
                    cachedView is not null)
                {
                    try
                    {
                        return await CreateFoundResponseAsync(cachedView, effectiveRequest, cacheKey, cancellationToken);
                    }
                    catch (Exception ex) when (IsMissingResourceException(ex))
                    {
                        _cache.Remove(cacheKey);
                    }
                }

                resolvedView = await ResolveStaticViewAsync(candidates, cancellationToken);
                if (resolvedView is null)
                {
                    return CdeViewResponse.Unavailable(
                        effectiveRequest.ViewAddress,
                        message: WorkflowMessages.CdeViewNotFoundInStaticStore(effectiveRequest.ViewAddress, _options.ContainerName));
                }

                if (ttlSeconds > 0)
                {
                    var cachedBytes = await TryReadCacheableBytesAsync(resolvedView, cancellationToken);
                    if (cachedBytes is not null)
                    {
                        resolvedView = resolvedView with { CachedBytes = cachedBytes };
                    }

                    _cache.Set(cacheKey, resolvedView, new MemoryCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(ttlSeconds),
                        Size = 1
                    });
                }
            }
            catch (Exception ex) when (IsMissingResourceException(ex))
            {
                _cache.Remove(cacheKey);
                return CdeViewResponse.Unavailable(
                    effectiveRequest.ViewAddress,
                    message: WorkflowMessages.CdeViewNotFoundInStaticStore(effectiveRequest.ViewAddress, _options.ContainerName));
            }
            finally
            {
                loadLock.Release();
            }

            try
            {
                return await CreateFoundResponseAsync(resolvedView, effectiveRequest, cacheKey, cancellationToken);
            }
            catch (Exception ex) when (IsMissingResourceException(ex))
            {
                _cache.Remove(cacheKey);
                return CdeViewResponse.Unavailable(
                    effectiveRequest.ViewAddress,
                    message: WorkflowMessages.CdeViewNotFoundInStaticStore(effectiveRequest.ViewAddress, _options.ContainerName));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
        }
    }

    private async Task<ResolvedStaticView?> ResolveStaticViewAsync(
        IReadOnlyList<string> candidates,
        CancellationToken cancellationToken)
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
                        return new ResolvedStaticView(candidate, IsBlob: true, LocalFullPath: null);
                    }
                }
            }
        }

        // 2. Fallback to optional local filesystem directory (for local dev / offline experiments)
        if (!string.IsNullOrWhiteSpace(_options.LocalPath) && Directory.Exists(_options.LocalPath))
        {
            var rootFullPath = Path.GetFullPath(_options.LocalPath);
            var rootWithSeparator = rootFullPath.EndsWith(Path.DirectorySeparatorChar)
                ? rootFullPath
                : rootFullPath + Path.DirectorySeparatorChar;

            foreach (var candidate in candidates)
            {
                if (Path.IsPathRooted(candidate))
                {
                    continue;
                }

                var localPath = Path.GetFullPath(Path.Combine(rootFullPath, candidate.Replace('/', Path.DirectorySeparatorChar)));
                if (!localPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (File.Exists(localPath))
                {
                    return new ResolvedStaticView(candidate, IsBlob: false, LocalFullPath: localPath, LastWriteTimeUtc: File.GetLastWriteTimeUtc(localPath));
                }
            }
        }

        return null;
    }

    private const int MaxCachedStaticViewBytes = 16 * 1024 * 1024;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _viewLoadLocks = new(StringComparer.Ordinal);

    private async Task<Result<CdeViewResponse>> CreateFoundResponseAsync(
        ResolvedStaticView view,
        CdeViewQueryRequest request,
        string cacheKey,
        CancellationToken cancellationToken)
    {
        Func<CancellationToken, Task<Stream>> streamFactory;
        if (view.CachedBytes is not null)
        {
            if (!view.IsBlob && !string.IsNullOrWhiteSpace(view.LocalFullPath))
            {
                if (!File.Exists(view.LocalFullPath))
                {
                    _cache.Remove(cacheKey);
                    throw new FileNotFoundException("Cached static CDE view file was deleted.", view.LocalFullPath);
                }

                if (view.LastWriteTimeUtc.HasValue &&
                    File.GetLastWriteTimeUtc(view.LocalFullPath) != view.LastWriteTimeUtc.Value)
                {
                    var refreshedBytes = await TryReadCacheableBytesAsync(view, cancellationToken);
                    if (refreshedBytes is not null)
                    {
                        var bytesUpdated = refreshedBytes;
                        streamFactory = _ => Task.FromResult<Stream>(new MemoryStream(bytesUpdated, writable: false));
                        var updatedDataset = await CreateDatasetAsync(
                            view.RelativePath,
                            streamFactory,
                            request.ResolvedFilters,
                            request.ColumnMapping,
                            cancellationToken);
                        return CdeViewResponse.Found(request.ViewAddress, updatedDataset);
                    }
                }
            }

            var bytes = view.CachedBytes;
            streamFactory = _ => Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
        }
        else
        {
            Func<CancellationToken, Task<Stream>> rawStreamFactory;
            if (view.IsBlob)
            {
                var container = blobServiceClient.GetBlobContainerClient(_options.ContainerName);
                var blob = container.GetBlobClient(view.RelativePath);
                rawStreamFactory = ct => blob.OpenReadAsync(cancellationToken: ct);
            }
            else
            {
                var localPath = view.LocalFullPath!;
                rawStreamFactory = _ => Task.FromResult<Stream>(File.OpenRead(localPath));
            }

            streamFactory = async ct =>
            {
                try
                {
                    return await rawStreamFactory(ct);
                }
                catch (Exception ex) when (IsMissingResourceException(ex))
                {
                    _cache.Remove(cacheKey);
                    throw;
                }
            };
        }

        var dataset = await CreateDatasetAsync(
            view.RelativePath,
            streamFactory,
            request.ResolvedFilters,
            request.ColumnMapping,
            cancellationToken);

        return CdeViewResponse.Found(request.ViewAddress, dataset);
    }

    private async Task<byte[]?> TryReadCacheableBytesAsync(ResolvedStaticView view, CancellationToken cancellationToken)
    {
        try
        {
            if (view.IsBlob)
            {
                var container = blobServiceClient.GetBlobContainerClient(_options.ContainerName);
                var blob = container.GetBlobClient(view.RelativePath);
                await using var stream = await blob.OpenReadAsync(cancellationToken: cancellationToken);
                return await ReadBoundedBytesAsync(stream, MaxCachedStaticViewBytes, cancellationToken);
            }

            if (!string.IsNullOrWhiteSpace(view.LocalFullPath))
            {
                var info = new FileInfo(view.LocalFullPath);
                if (info.Exists && info.Length <= MaxCachedStaticViewBytes)
                {
                    return await File.ReadAllBytesAsync(view.LocalFullPath, cancellationToken);
                }
            }
        }
        catch (Exception ex) when (IsMissingResourceException(ex))
        {
            throw;
        }
        catch
        {
            // Fall back to streaming per query if byte pre-buffering fails.
        }

        return null;
    }

    private static async Task<byte[]?> ReadBoundedBytesAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[64 * 1024];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
            if (read == 0)
            {
                return ms.ToArray();
            }

            total += read;
            if (total > maxBytes)
            {
                return null;
            }

            ms.Write(buffer, 0, read);
        }
    }

    private static bool IsMissingResourceException(Exception ex)
    {
        return ex is FileNotFoundException or DirectoryNotFoundException ||
               (ex is RequestFailedException rfe &&
                (rfe.Status == 404 ||
                 string.Equals(rfe.ErrorCode, "BlobNotFound", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(rfe.ErrorCode, "ContainerNotFound", StringComparison.OrdinalIgnoreCase)));
    }

    private static string StripSchemePrefix(string? viewAddress)
    {
        if (string.IsNullOrWhiteSpace(viewAddress))
        {
            return string.Empty;
        }

        var trimmed = viewAddress.Trim();
        var prefix = $"{ConnectorId}://";
        return trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[prefix.Length..]
            : trimmed;
    }

    private string BuildCacheKey(string viewAddress) =>
        $"cde-static::{_options.ContainerName}::{_options.LocalPath}::{viewAddress.Trim().ToLowerInvariant()}";

    private sealed record ResolvedStaticView(
        string RelativePath,
        bool IsBlob,
        string? LocalFullPath,
        byte[]? CachedBytes = null,
        DateTime? LastWriteTimeUtc = null);

    internal static IReadOnlyList<string> BuildCandidateRelativePaths(string viewAddress)
    {
        var normalised = viewAddress.Trim().Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(normalised) || normalised.Contains("..", StringComparison.Ordinal))
        {
            return [];
        }

        // If caller explicitly supplied a supported file extension, include both exact and dotted-stem-to-slash forms
        var ext = Path.GetExtension(normalised);
        if (ExtensionPriority.Contains(ext, StringComparer.OrdinalIgnoreCase))
        {
            var stem = normalised[..^ext.Length];
            if (stem.Contains('.', StringComparison.Ordinal))
            {
                var slashedStem = stem.Replace('.', '/').TrimStart('/');
                if (!string.IsNullOrWhiteSpace(slashedStem))
                {
                    var slashedWithExt = $"{slashedStem}{ext}";
                    if (!string.Equals(slashedWithExt, normalised, StringComparison.OrdinalIgnoreCase))
                    {
                        return [normalised, slashedWithExt];
                    }
                }
            }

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
