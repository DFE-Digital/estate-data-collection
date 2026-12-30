using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Declarative rule instructing <c>DraftPayloadMerger</c> to merge objects inside the JSON array at
/// <see cref="ArrayPath"/> by matching key property values instead of replacing the entire array.
/// Supports arbitrarily nested array paths using <c>*</c> element wildcards
/// (e.g. <c>/entities</c>, <c>/answerSets</c>, <c>/answerSets/*/answers</c>, <c>/orders/*/items</c>).
/// </summary>
public sealed record KeyedArrayMergeRule(
    string ArrayPath,
    IReadOnlyList<string> KeyFields,
    IReadOnlyList<string>? FallbackKeyFields = null)
{
    public KeyedArrayMergeRule Normalise()
    {
        var path = NormaliseArrayPath(ArrayPath);
        var keys = (KeyFields ?? [])
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var fallback = FallbackKeyFields is { Count: > 0 }
            ? FallbackKeyFields
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray()
            : null;

        return new KeyedArrayMergeRule(
            ArrayPath: path,
            KeyFields: keys,
            FallbackKeyFields: fallback is { Length: > 0 } ? fallback : null);
    }

    public Result ValidateDefinition(string prefix = "validationPolicy.keyedArrayMergeRules")
    {
        if (string.IsNullOrWhiteSpace(ArrayPath))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError($"{prefix}.arrayPath", "Keyed array merge rule arrayPath cannot be empty.")]);
        }

        if (KeyFields is not { Count: > 0 } || KeyFields.All(string.IsNullOrWhiteSpace))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError($"{prefix}.keyFields", $"Keyed array merge rule for '{ArrayPath}' must specify at least one keyField.")]);
        }

        return Result.Success();
    }

    public static string NormaliseArrayPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return string.Empty;
        }

        var trimmed = rawPath.Trim();
        if (trimmed.StartsWith("$.", StringComparison.Ordinal))
        {
            trimmed = "/" + trimmed[2..].Replace('.', '/');
        }
        else if (!trimmed.StartsWith('/'))
        {
            trimmed = "/" + trimmed.Replace('.', '/');
        }

        return trimmed.TrimEnd('/');
    }
}
