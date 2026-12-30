using System.Text.Json.Nodes;

namespace EstateDataCollection.Application.Abstraction.Dialects.Contexts;

/// <summary>
/// Context handed to <see cref="Capabilities.IDialectEntityExtractor.ExtractPayloadEntities"/>
/// during <c>PayloadEntityEnrichmentWorkflowStep</c>.
/// Supports generic named entity buckets via <see cref="AddBucketItem"/> alongside standard
/// convenience helpers for common estate buckets (<c>sites</c>, <c>blocks</c>, <c>evidence</c>).
/// </summary>
public sealed class PayloadEntityExtractionContext
{
    public const string SitesBucket = "sites";
    public const string BlocksBucket = "blocks";
    public const string EvidenceBucket = "evidence";

    private readonly Dictionary<string, Action<string?>> _bucketCallbacks;

    public PayloadEntityExtractionContext(
        JsonObject rootObject,
        Action<string?> addSiteId,
        Action<string?> addBlockId,
        Action<string?> addEvidenceId,
        IReadOnlyDictionary<string, Action<string?>>? additionalBuckets = null)
    {
        RootObject = rootObject;
        _bucketCallbacks = new Dictionary<string, Action<string?>>(StringComparer.OrdinalIgnoreCase)
        {
            [SitesBucket] = addSiteId,
            [BlocksBucket] = addBlockId,
            [EvidenceBucket] = addEvidenceId
        };

        if (additionalBuckets is not null)
        {
            foreach (var (key, callback) in additionalBuckets)
            {
                if (!string.IsNullOrWhiteSpace(key) && callback is not null)
                {
                    _bucketCallbacks[key] = callback;
                }
            }
        }
    }

    public JsonObject RootObject { get; }

    public void AddBucketItem(string bucketKey, string? id)
    {
        if (!string.IsNullOrWhiteSpace(bucketKey) &&
            _bucketCallbacks.TryGetValue(bucketKey, out var callback))
        {
            callback(id);
        }
    }

    public void AddSiteId(string? id) => AddBucketItem(SitesBucket, id);

    public void AddBlockId(string? id) => AddBucketItem(BlocksBucket, id);

    public void AddEvidenceId(string? id) => AddBucketItem(EvidenceBucket, id);
}
