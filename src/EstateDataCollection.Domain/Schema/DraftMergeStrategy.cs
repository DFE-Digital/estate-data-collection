using System.Text.Json.Serialization;

namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Strategy used by <c>DraftPayloadMerger</c> when combining sequential draft payloads for a submission.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DraftMergeStrategy>))]
public enum DraftMergeStrategy
{
    /// <summary>
    /// Standard RFC 7396 JSON Merge Patch (arrays replaced wholesale; default for flat/legacy schemas).
    /// </summary>
    Rfc7396 = 0,

    /// <summary>
    /// Generic keyed-array merge driven by <see cref="SchemaValidationPolicy.KeyedArrayMergeRules"/>
    /// (or dialect-supplied keyed merge rules), merging array elements by composite key instead of
    /// wholesale array replacement.
    /// </summary>
    KeyedArray = 1
}
