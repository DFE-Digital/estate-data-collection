using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using EstateDataCollection.Common;

namespace EstateDataCollection.Admin.UI.Assets;

public static class EmbeddedUiAssetProvider
{
    private sealed record CachedAsset(
        byte[] Bytes,
        byte[]? BrotliBytes,
        byte[]? GzipBytes,
        string ContentType,
        string ETag);

    private static readonly Assembly ResourceAssembly = typeof(EmbeddedUiAssetProvider).Assembly;
    private static readonly ConcurrentDictionary<string, CachedAsset> AssetCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "application/javascript; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".ico"] = "image/x-icon",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2"
    };

    private static readonly HashSet<string> CompressibleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".css",
        ".js",
        ".json",
        ".svg"
    };

    public static bool TryReadAsset(string? relativePath, out byte[] bytes, out string contentType)
        => TryReadAsset(relativePath, out bytes, out contentType, out _);

    public static bool TryReadAsset(
        string? relativePath,
        out byte[] bytes,
        out string contentType,
        out string etag)
    {
        if (TryGetCachedAsset(relativePath, out var cached))
        {
            bytes = cached.Bytes;
            contentType = cached.ContentType;
            etag = cached.ETag;
            return true;
        }

        bytes = [];
        contentType = "application/octet-stream";
        etag = string.Empty;
        return false;
    }

    public static bool TryReadNegotiatedAsset(
        string? relativePath,
        string? acceptEncodingHeader,
        out byte[] bytes,
        out string contentType,
        out string etag,
        out string? contentEncoding)
    {
        contentEncoding = null;
        if (!TryGetCachedAsset(relativePath, out var cached))
        {
            bytes = [];
            contentType = "application/octet-stream";
            etag = string.Empty;
            return false;
        }

        contentType = cached.ContentType;
        etag = cached.ETag;

        if (!string.IsNullOrWhiteSpace(acceptEncodingHeader))
        {
            if (cached.BrotliBytes is not null &&
                AcceptsEncoding(acceptEncodingHeader, "br"))
            {
                bytes = cached.BrotliBytes;
                contentEncoding = "br";
                return true;
            }

            if (cached.GzipBytes is not null &&
                AcceptsEncoding(acceptEncodingHeader, "gzip"))
            {
                bytes = cached.GzipBytes;
                contentEncoding = "gzip";
                return true;
            }
        }

        bytes = cached.Bytes;
        return true;
    }

    private static bool TryGetCachedAsset(string? relativePath, out CachedAsset cached)
    {
        cached = null!;
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        var sanitized = relativePath.Trim().TrimStart('/').Replace('\\', '/');
        if (sanitized.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        if (!AssetCache.TryGetValue(sanitized, out var existing))
        {
            existing = LoadAsset(sanitized);
            if (existing is null)
            {
                return false;
            }

            AssetCache.TryAdd(sanitized, existing);
        }

        cached = existing;
        return true;
    }

    private static bool AcceptsEncoding(string acceptEncodingHeader, string encoding)
    {
        foreach (var rawPart in acceptEncodingHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var semiIdx = rawPart.IndexOf(';');
            var token = semiIdx >= 0 ? rawPart[..semiIdx].Trim() : rawPart;
            if (!string.Equals(token, encoding, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (semiIdx >= 0 && rawPart[(semiIdx + 1)..].Contains("q=0", StringComparison.OrdinalIgnoreCase) &&
                !rawPart[(semiIdx + 1)..].Contains("q=0.", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        return false;
    }

    private static CachedAsset? LoadAsset(string sanitized)
    {
        var stream = ResourceAssembly.GetManifestResourceStream($"wwwroot/{sanitized}")
            ?? ResourceAssembly.GetManifestResourceStream($"wwwroot/assets/{sanitized}");

        if (stream is null)
        {
            return null;
        }

        byte[] loadedBytes;
        using (stream)
        {
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            loadedBytes = ms.ToArray();
        }

        var ext = Path.GetExtension(sanitized);
        var mappedContentType = ContentTypes.TryGetValue(ext, out var mapped)
            ? mapped
            : "application/octet-stream";

        byte[]? brotliBytes = null;
        byte[]? gzipBytes = null;
        if (CompressibleExtensions.Contains(ext) && loadedBytes.Length >= 512)
        {
            var br = CompressBrotli(loadedBytes);
            if (br.Length < loadedBytes.Length)
            {
                brotliBytes = br;
            }

            var gz = CompressGzip(loadedBytes);
            if (gz.Length < loadedBytes.Length)
            {
                gzipBytes = gz;
            }
        }

        var hashHex = Convert.ToHexStringLower(SHA256.HashData(loadedBytes))[..16];
        var etag = $"\"{AppVersionProvider.Version}-{hashHex}\"";
        return new CachedAsset(loadedBytes, brotliBytes, gzipBytes, mappedContentType, etag);
    }

    private static byte[] CompressBrotli(byte[] input)
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            brotli.Write(input, 0, input.Length);
        }

        return output.ToArray();
    }

    private static byte[] CompressGzip(byte[] input)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(input, 0, input.Length);
        }

        return output.ToArray();
    }
}
