using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Domain.Submission;

/// <summary>
/// Merges chronological draft payloads into a single consolidated JSON document.
/// Supports standard RFC 7396 JSON Merge Patch (default) and generic recursive keyed-array merging
/// driven by declarative <see cref="KeyedArrayMergeRule"/> definitions (no schema-specific field names).
/// </summary>
public static class DraftPayloadMerger
{
    public static Result<string> Merge(IReadOnlyList<SubmissionDraftItem> draftItems)
    {
        return Merge(draftItems, keyedArrayRules: null);
    }

    public static Result<string> Merge(
        IReadOnlyList<SubmissionDraftItem> draftItems,
        DraftMergeStrategy strategy,
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules = null)
    {
        var effectiveRules = strategy != DraftMergeStrategy.Rfc7396 ? keyedArrayRules : null;
        return Merge(draftItems, effectiveRules);
    }

    public static Result<string> Merge(
        IReadOnlyList<SubmissionDraftItem> draftItems,
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules)
    {
        if (draftItems is null || draftItems.Count == 0)
        {
            return Error.Validation(ErrorCodes.PayloadEmpty);
        }

        if (draftItems.Count == 1)
        {
            return ValidateSinglePayload(draftItems[0].PayloadJson);
        }

        var ordered = draftItems
            .OrderBy(i => i.BlobName, StringComparer.Ordinal)
            .ThenBy(i => i.CreatedAtUtc)
            .Select(i => i.PayloadJson)
            .ToList();

        return MergeJsonPayloads(ordered, keyedArrayRules);
    }

    public static Result<string> MergeJsonPayloads(IReadOnlyList<string> payloads)
    {
        return MergeJsonPayloads(payloads, keyedArrayRules: null);
    }

    public static Result<string> MergeJsonPayloads(
        IReadOnlyList<string> payloads,
        DraftMergeStrategy strategy,
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules = null)
    {
        var effectiveRules = strategy != DraftMergeStrategy.Rfc7396 ? keyedArrayRules : null;
        return MergeJsonPayloads(payloads, effectiveRules);
    }

    public static Result<string> MergeJsonPayloads(
        IReadOnlyList<string> payloads,
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules)
    {
        if (payloads is null || payloads.Count == 0)
        {
            return Error.Validation(ErrorCodes.PayloadEmpty);
        }

        if (payloads.Count == 1)
        {
            return ValidateSinglePayload(payloads[0]);
        }

        var rulesByPath = BuildRuleIndex(keyedArrayRules);
        JsonNode? merged = null;

        for (var i = 0; i < payloads.Count; i++)
        {
            var raw = payloads[i];
            if (string.IsNullOrWhiteSpace(raw))
            {
                return Error.Validation(ErrorCodes.PayloadEmpty);
            }

            JsonNode? next;
            try
            {
                next = JsonNode.Parse(raw);
            }
            catch (JsonException ex)
            {
                return Error.Validation(ErrorCodes.JsonMalformed, new { ex.Message });
            }

            if (next is null)
            {
                return Error.Validation(ErrorCodes.PayloadEmpty);
            }

            merged = merged is null
                ? next
                : rulesByPath.Count > 0
                    ? ApplyKeyedMerge(merged, next, string.Empty, rulesByPath)
                    : ApplyMergePatch(merged, next);
        }

        if (merged is null)
        {
            return Error.Validation(ErrorCodes.PayloadEmpty);
        }

        return merged.ToJsonString();
    }

    private static Dictionary<string, KeyedArrayMergeRule> BuildRuleIndex(IReadOnlyList<KeyedArrayMergeRule>? rules)
    {
        var map = new Dictionary<string, KeyedArrayMergeRule>(StringComparer.Ordinal);
        if (rules is not { Count: > 0 })
        {
            return map;
        }

        foreach (var rawRule in rules)
        {
            if (rawRule is null)
            {
                continue;
            }

            var norm = rawRule.Normalise();
            if (!string.IsNullOrWhiteSpace(norm.ArrayPath) && norm.KeyFields.Count > 0)
            {
                map[norm.ArrayPath] = norm;
            }
        }

        return map;
    }

    private static JsonNode? ApplyKeyedMerge(
        JsonNode? target,
        JsonNode? patch,
        string currentPath,
        IReadOnlyDictionary<string, KeyedArrayMergeRule> rulesByPath)
    {
        if (patch is not JsonObject patchObj)
        {
            return patch?.DeepClone();
        }

        var targetObj = target as JsonObject ?? new JsonObject();

        foreach (var kvp in patchObj)
        {
            if (kvp.Value is null)
            {
                targetObj.Remove(kvp.Key);
                continue;
            }

            var childPath = string.IsNullOrEmpty(currentPath)
                ? "/" + kvp.Key
                : currentPath + "/" + kvp.Key;

            if (kvp.Value is JsonArray patchArray &&
                targetObj.TryGetPropertyValue(kvp.Key, out var existingNode) &&
                existingNode is JsonArray targetArray &&
                rulesByPath.TryGetValue(childPath, out var arrayRule))
            {
                targetObj[kvp.Key] = MergeObjectArrayByRule(targetArray, patchArray, childPath, arrayRule, rulesByPath);
                continue;
            }

            if (targetObj.TryGetPropertyValue(kvp.Key, out var existingValue) &&
                existingValue is JsonObject &&
                kvp.Value is JsonObject)
            {
                var mergedChild = ApplyKeyedMerge(existingValue, kvp.Value, childPath, rulesByPath);
                if (!ReferenceEquals(mergedChild, existingValue))
                {
                    targetObj[kvp.Key] = mergedChild;
                }
            }
            else
            {
                targetObj[kvp.Key] = kvp.Value.DeepClone();
            }
        }

        return targetObj;
    }

    private static JsonArray MergeObjectArrayByRule(
        JsonArray targetArray,
        JsonArray patchArray,
        string arrayPath,
        KeyedArrayMergeRule rule,
        IReadOnlyDictionary<string, KeyedArrayMergeRule> rulesByPath)
    {
        var elementPath = arrayPath + "/*";
        var result = new JsonArray();
        var indexByKey = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var item in targetArray)
        {
            var cloned = item?.DeepClone();
            if (cloned is JsonObject obj && ExtractCompositeKey(obj, rule) is { } key)
            {
                indexByKey[key] = result.Count;
            }

            result.Add(cloned);
        }

        foreach (var item in patchArray)
        {
            var cloned = item?.DeepClone();
            if (cloned is JsonObject patchObj &&
                ExtractCompositeKey(patchObj, rule) is { } key &&
                indexByKey.TryGetValue(key, out var existingIdx) &&
                result[existingIdx] is JsonObject existingObj)
            {
                var merged = ApplyKeyedMerge(existingObj, patchObj, elementPath, rulesByPath);
                if (!ReferenceEquals(merged, existingObj))
                {
                    result[existingIdx] = merged;
                }
            }
            else
            {
                if (cloned is JsonObject newObj && ExtractCompositeKey(newObj, rule) is { } newKey)
                {
                    indexByKey[newKey] = result.Count;
                }

                result.Add(cloned);
            }
        }

        return result;
    }

    private static string? ExtractCompositeKey(JsonObject obj, KeyedArrayMergeRule rule)
    {
        var primary = TryExtractKeyParts(obj, rule.KeyFields);
        if (primary is not null)
        {
            return primary;
        }

        if (rule.FallbackKeyFields is { Count: > 0 })
        {
            return TryExtractKeyParts(obj, rule.FallbackKeyFields);
        }

        return null;
    }

    private static string? TryExtractKeyParts(JsonObject obj, IReadOnlyList<string> fields)
    {
        if (fields.Count == 1)
        {
            return TryReadScalarKey(obj, fields[0]);
        }

        var parts = new string[fields.Count];
        for (var i = 0; i < fields.Count; i++)
        {
            var val = TryReadScalarKey(obj, fields[i]);
            if (val is null)
            {
                return null;
            }

            parts[i] = val;
        }

        return string.Join('\u001F', parts);
    }

    private static string? TryReadScalarKey(JsonObject obj, string propertyName)
    {
        if (!obj.TryGetPropertyValue(propertyName, out var node) || node is not JsonValue jv)
        {
            return null;
        }

        if (jv.TryGetValue<string>(out var s))
        {
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        }

        var raw = jv.ToJsonString();
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    private static Result<string> ValidateSinglePayload(string rawPayload)
    {
        if (string.IsNullOrWhiteSpace(rawPayload))
        {
            return Error.Validation(ErrorCodes.PayloadEmpty);
        }

        try
        {
            using var _ = JsonDocument.Parse(rawPayload);
            return rawPayload;
        }
        catch (JsonException ex)
        {
            return Error.Validation(ErrorCodes.JsonMalformed, new { ex.Message });
        }
    }

    private static JsonNode? ApplyMergePatch(JsonNode? target, JsonNode? patch)
    {
        if (patch is not JsonObject patchObj)
        {
            return patch?.DeepClone();
        }

        var targetObj = target as JsonObject ?? new JsonObject();

        foreach (var kvp in patchObj)
        {
            if (kvp.Value is null)
            {
                targetObj.Remove(kvp.Key);
                continue;
            }

            if (targetObj.TryGetPropertyValue(kvp.Key, out var existingValue) &&
                existingValue is JsonObject &&
                kvp.Value is JsonObject)
            {
                var mergedChild = ApplyMergePatch(existingValue, kvp.Value);
                if (!ReferenceEquals(mergedChild, existingValue))
                {
                    targetObj[kvp.Key] = mergedChild;
                }
            }
            else
            {
                targetObj[kvp.Key] = kvp.Value.DeepClone();
            }
        }

        return targetObj;
    }
}
