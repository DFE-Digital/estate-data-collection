using System.Globalization;
using System.Text.Json;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Domain.Submission;

/// <summary>
/// Represents an extracted establishment identifier (e.g. URN, UKPRN, LAEstab, or custom scalar key)
/// resolved from a submission payload using the schema's configured pointer.
/// </summary>
public readonly record struct SubmissionIdentifier
{
    public string Type { get; }
    public string Value { get; }

    public int? AsPositiveInt =>
        int.TryParse(Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : null;

    private SubmissionIdentifier(string type, string value)
    {
        Type = type;
        Value = value;
    }

    public static Result<SubmissionIdentifier> Create(string? type, string? rawValue)
    {
        var effectiveType = !string.IsNullOrWhiteSpace(type)
            ? type.Trim()
            : SchemaIdentifierConfig.NoneType;

        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return CreateValidationError(DomainMessages.IdentifierCannotBeEmpty(effectiveType));
        }

        var trimmed = rawValue.Trim();
        if (trimmed.Contains('/') || trimmed.Contains('\\') || trimmed.Contains("..", StringComparison.Ordinal))
        {
            return CreateValidationError(DomainMessages.IdentifierUnsafePartitionChars(effectiveType, trimmed));
        }

        return new SubmissionIdentifier(effectiveType, trimmed);
    }

    /// <summary>
    /// Extracts an identifier from a JSON payload along the configured path(s), distinguishing between
    /// "NotPresent" (absent or explicit JSON null) and "Invalid" (wrong type, empty, unsafe path chars).
    /// Format or range rules belong in the schema contract rather than identifier type labels.
    /// </summary>
    public static Result<IdentifierExtractionOutcome> InspectPayload(
        string? jsonPayload,
        IReadOnlyList<string>? jsonPaths = null,
        string? identifierType = null)
    {
        if (string.IsNullOrWhiteSpace(jsonPayload))
        {
            return Error.Validation(ErrorCodes.PayloadEmpty);
        }

        var effectiveType = !string.IsNullOrWhiteSpace(identifierType)
            ? identifierType.Trim()
            : SchemaIdentifierConfig.NoneType;

        var pathsToSearch = jsonPaths ?? [];

        try
        {
            using var doc = JsonDocument.Parse(jsonPayload);
            var firstNormalizedPath = TryFormatPointer(pathsToSearch.FirstOrDefault());

            foreach (var rawPath in pathsToSearch)
            {
                if (!SchemaIdentifierConfig.TryParsePointerSegments(rawPath, out var segments))
                {
                    continue;
                }

                var pointerPath = SchemaIdentifierConfig.ToJsonPointer(segments);
                if (!TryNavigateSegments(doc.RootElement, segments, out var element))
                {
                    continue;
                }

                if (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined)
                {
                    return new IdentifierExtractionOutcome(
                        IdentifierExtractionStatus.NotPresent,
                        MatchedPath: pointerPath);
                }

                if (element.ValueKind == JsonValueKind.Number)
                {
                    var numText = element.GetRawText();
                    var createNum = Create(effectiveType, numText);
                    return createNum.IsSuccess
                        ? new IdentifierExtractionOutcome(IdentifierExtractionStatus.Found, createNum.Value, pointerPath)
                        : new IdentifierExtractionOutcome(IdentifierExtractionStatus.Invalid, MatchedPath: pointerPath, ErrorMessage: createNum.Error.Description);
                }

                if (element.ValueKind == JsonValueKind.String)
                {
                    var strVal = element.GetString();
                    if (string.IsNullOrWhiteSpace(strVal))
                    {
                        return new IdentifierExtractionOutcome(
                            IdentifierExtractionStatus.Invalid,
                            MatchedPath: pointerPath,
                            ErrorMessage: DomainMessages.IdentifierAtPathCannotBeEmpty(effectiveType, pointerPath));
                    }

                    var createStr = Create(effectiveType, strVal);
                    return createStr.IsSuccess
                        ? new IdentifierExtractionOutcome(IdentifierExtractionStatus.Found, createStr.Value, pointerPath)
                        : new IdentifierExtractionOutcome(IdentifierExtractionStatus.Invalid, MatchedPath: pointerPath, ErrorMessage: createStr.Error.Description);
                }

                return new IdentifierExtractionOutcome(
                    IdentifierExtractionStatus.Invalid,
                    MatchedPath: pointerPath,
                    ErrorMessage: DomainMessages.IdentifierMustBeScalar(effectiveType, pointerPath, element.ValueKind));
            }

            return new IdentifierExtractionOutcome(
                IdentifierExtractionStatus.NotPresent,
                MatchedPath: firstNormalizedPath);
        }
        catch (JsonException)
        {
            return Error.Validation(ErrorCodes.JsonMalformed);
        }
    }

    /// <summary>
    /// Extracts an identifier from a JSON payload using a generic <see cref="IndirectIdentifierLookup"/>
    /// (finding a matching item inside an array by key/fallback property and reading its scalar value property).
    /// </summary>
    public static Result<IdentifierExtractionOutcome> InspectIndirectLookup(
        string? jsonPayload,
        IndirectIdentifierLookup lookup,
        string? identifierType = null)
    {
        ArgumentNullException.ThrowIfNull(lookup);

        if (string.IsNullOrWhiteSpace(jsonPayload))
        {
            return Error.Validation(ErrorCodes.PayloadEmpty);
        }

        var effectiveType = !string.IsNullOrWhiteSpace(identifierType)
            ? identifierType.Trim()
            : SchemaIdentifierConfig.NoneType;

        var norm = lookup.Normalise();
        if (!SchemaIdentifierConfig.TryParsePointerSegments(norm.ArrayPointer, out var arraySegments))
        {
            return new IdentifierExtractionOutcome(IdentifierExtractionStatus.NotPresent, MatchedPath: norm.ArrayPointer);
        }

        try
        {
            using var doc = JsonDocument.Parse(jsonPayload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new IdentifierExtractionOutcome(IdentifierExtractionStatus.NotPresent, MatchedPath: norm.MatchValuePointer ?? norm.ArrayPointer);
            }

            string? expectedKey = null;
            var hasExplicitMatchValue = false;
            if (!string.IsNullOrWhiteSpace(norm.MatchValuePointer) &&
                SchemaIdentifierConfig.TryParsePointerSegments(norm.MatchValuePointer, out var keySegments) &&
                TryNavigateSegments(root, keySegments, out var keyEl) &&
                keyEl.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                expectedKey = keyEl.ValueKind == JsonValueKind.String ? keyEl.GetString()?.Trim() : keyEl.GetRawText();
                hasExplicitMatchValue = !string.IsNullOrWhiteSpace(expectedKey);
            }

            if (!TryNavigateSegments(root, arraySegments, out var arrayEl) || arrayEl.ValueKind != JsonValueKind.Array)
            {
                return new IdentifierExtractionOutcome(IdentifierExtractionStatus.NotPresent, MatchedPath: norm.ArrayPointer);
            }

            JsonElement? matchedItem = null;
            var matchedIndex = -1;
            JsonElement? fallbackItem = null;
            var fallbackIndex = -1;

            var itemIndex = 0;
            foreach (var item in arrayEl.EnumerateArray())
            {
                var currentIndex = itemIndex++;
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (hasExplicitMatchValue &&
                    TryGetPropertyFlexible(item, norm.MatchKeyProperty, out var itemKeyEl) &&
                    itemKeyEl.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                {
                    var itemKey = itemKeyEl.ValueKind == JsonValueKind.String
                        ? itemKeyEl.GetString()?.Trim()
                        : itemKeyEl.GetRawText();
                    if (string.Equals(itemKey, expectedKey, StringComparison.Ordinal))
                    {
                        matchedItem = item;
                        matchedIndex = currentIndex;
                        break;
                    }
                }

                if (!hasExplicitMatchValue &&
                    fallbackItem is null &&
                    !string.IsNullOrWhiteSpace(norm.FallbackMatchProperty) &&
                    !string.IsNullOrWhiteSpace(norm.FallbackMatchValue))
                {
                    var absentOk = string.IsNullOrWhiteSpace(norm.FallbackAbsentProperty) ||
                                   !TryGetPropertyFlexible(item, norm.FallbackAbsentProperty, out var absEl) ||
                                   absEl.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ||
                                   (absEl.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(absEl.GetString()));

                    if (absentOk &&
                        TryGetPropertyFlexible(item, norm.FallbackMatchProperty, out var fbEl) &&
                        fbEl.ValueKind == JsonValueKind.String &&
                        string.Equals(fbEl.GetString()?.Trim(), norm.FallbackMatchValue, StringComparison.OrdinalIgnoreCase))
                    {
                        fallbackItem = item;
                        fallbackIndex = currentIndex;
                    }
                }
            }

            // Security: when the payload explicitly supplied MatchValuePointer (e.g. /rootEntityId)
            // and no matching entity exists, never fall back silently to a different entity.
            var target = hasExplicitMatchValue ? matchedItem : (matchedItem ?? fallbackItem);
            var targetIndex = hasExplicitMatchValue ? matchedIndex : (matchedIndex >= 0 ? matchedIndex : fallbackIndex);
            if (target is null)
            {
                return new IdentifierExtractionOutcome(
                    IdentifierExtractionStatus.NotPresent,
                    MatchedPath: norm.MatchValuePointer ?? norm.ArrayPointer);
            }

            var escapedValueProp = norm.ValueProperty.Replace("~", "~0").Replace("/", "~1");
            var pointerPath = $"{norm.ArrayPointer}/{targetIndex}/{escapedValueProp}";

            if (!TryGetPropertyFlexible(target.Value, norm.ValueProperty, out var valEl) ||
                valEl.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return new IdentifierExtractionOutcome(IdentifierExtractionStatus.NotPresent, MatchedPath: pointerPath);
            }

            string? rawValue = valEl.ValueKind switch
            {
                JsonValueKind.String => valEl.GetString(),
                JsonValueKind.Number => valEl.GetRawText(),
                _ => null
            };

            if (rawValue is null)
            {
                return new IdentifierExtractionOutcome(
                    IdentifierExtractionStatus.Invalid,
                    MatchedPath: pointerPath,
                    ErrorMessage: DomainMessages.IdentifierMustBeScalar(effectiveType, pointerPath, valEl.ValueKind));
            }

            var created = Create(effectiveType, rawValue);
            return created.IsSuccess
                ? new IdentifierExtractionOutcome(IdentifierExtractionStatus.Found, created.Value, pointerPath)
                : new IdentifierExtractionOutcome(IdentifierExtractionStatus.Invalid, MatchedPath: pointerPath, ErrorMessage: created.Error.Description);
        }
        catch (JsonException)
        {
            return Error.Validation(ErrorCodes.JsonMalformed);
        }
    }

    private static Error CreateValidationError(string message)
    {
        return Error.Validation(ErrorCodes.PayloadInvalidIdentifier, new { Message = message });
    }

    private static string? TryFormatPointer(string? rawPath)
    {
        return SchemaIdentifierConfig.TryParsePointerSegments(rawPath, out var segments)
            ? SchemaIdentifierConfig.ToJsonPointer(segments)
            : rawPath;
    }

    private static bool TryNavigateSegments(JsonElement root, IReadOnlyList<string> segments, out JsonElement element)
    {
        element = root;
        var current = root;

        foreach (var segment in segments)
        {
            if (current.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!TryGetPropertyFlexible(current, segment, out var next))
            {
                return false;
            }

            current = next;
        }

        element = current;
        return true;
    }

    private static bool TryGetPropertyFlexible(JsonElement obj, string propertyName, out JsonElement value)
    {
        if (obj.TryGetProperty(propertyName, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    public override string ToString()
    {
        return Value;
    }
}
