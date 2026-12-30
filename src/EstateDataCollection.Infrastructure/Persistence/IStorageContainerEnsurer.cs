using System.Collections.Concurrent;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace EstateDataCollection.Infrastructure.Persistence;

/// <summary>
/// Process-wide cached container bootstrap helper eliminating repeated <c>CreateIfNotExistsAsync</c>
/// HTTP round-trips across Blob Storage repositories (ADR 0016, ADR 0036).
/// </summary>
public interface IStorageContainerEnsurer
{
    Task<BlobContainerClient> GetEnsuredContainerAsync(
        BlobServiceClient client,
        string containerName,
        PublicAccessType accessType = PublicAccessType.None,
        CancellationToken cancellationToken = default);
}

public sealed class StorageContainerEnsurer : IStorageContainerEnsurer
{
    private readonly ConcurrentDictionary<string, bool> _ensured = new(StringComparer.OrdinalIgnoreCase);

    public async Task<BlobContainerClient> GetEnsuredContainerAsync(
        BlobServiceClient client,
        string containerName,
        PublicAccessType accessType = PublicAccessType.None,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);

        var container = client.GetBlobContainerClient(containerName);
        var cacheKey = $"{client.AccountName ?? "default"}::{containerName}";

        if (!_ensured.ContainsKey(cacheKey))
        {
            await container.CreateIfNotExistsAsync(accessType, cancellationToken: cancellationToken);
            _ensured.TryAdd(cacheKey, true);
        }

        return container;
    }
}
