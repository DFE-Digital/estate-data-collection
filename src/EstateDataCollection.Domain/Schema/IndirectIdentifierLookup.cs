using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Declarative indirect identifier lookup for schemas where the establishment/subject identifier lives
/// inside an array item matched by key (for example: match <c>entities[].entityId == /rootEntityId</c>
/// and read <c>businessKey</c>, or any other array-backed entity graph).
/// </summary>
public sealed record IndirectIdentifierLookup
{
    public required string ArrayPointer { get; init; }
    public required string MatchKeyProperty { get; init; }
    public string? MatchValuePointer { get; init; }
    public string? FallbackMatchProperty { get; init; }
    public string? FallbackMatchValue { get; init; }
    public string? FallbackAbsentProperty { get; init; }
    public required string ValueProperty { get; init; }

    public IndirectIdentifierLookup Normalise()
    {
        return this with
        {
            ArrayPointer = NormalisePointer(ArrayPointer),
            MatchKeyProperty = MatchKeyProperty?.Trim() ?? string.Empty,
            MatchValuePointer = string.IsNullOrWhiteSpace(MatchValuePointer) ? null : NormalisePointer(MatchValuePointer),
            FallbackMatchProperty = string.IsNullOrWhiteSpace(FallbackMatchProperty) ? null : FallbackMatchProperty.Trim(),
            FallbackMatchValue = string.IsNullOrWhiteSpace(FallbackMatchValue) ? null : FallbackMatchValue.Trim(),
            FallbackAbsentProperty = string.IsNullOrWhiteSpace(FallbackAbsentProperty) ? null : FallbackAbsentProperty.Trim(),
            ValueProperty = ValueProperty?.Trim() ?? string.Empty
        };
    }

    public Result ValidateDefinition(string prefix = "identifierConfig.indirectLookup")
    {
        if (string.IsNullOrWhiteSpace(ArrayPointer) || !SchemaIdentifierConfig.TryParsePointerSegments(ArrayPointer, out _))
        {
            return Error.Validation(
                ErrorCodes.SchemaInvalidIdentifierConfig,
                new { Message = $"Indirect identifier arrayPointer '{ArrayPointer}' is not a valid JSON Pointer." },
                [new ValidationError($"{prefix}.arrayPointer", $"Invalid arrayPointer '{ArrayPointer}'.")]);
        }

        if (string.IsNullOrWhiteSpace(MatchKeyProperty))
        {
            return Error.Validation(
                ErrorCodes.SchemaInvalidIdentifierConfig,
                new { Message = "Indirect identifier matchKeyProperty is required." },
                [new ValidationError($"{prefix}.matchKeyProperty", "matchKeyProperty is required.")]);
        }

        if (string.IsNullOrWhiteSpace(ValueProperty))
        {
            return Error.Validation(
                ErrorCodes.SchemaInvalidIdentifierConfig,
                new { Message = "Indirect identifier valueProperty is required." },
                [new ValidationError($"{prefix}.valueProperty", "valueProperty is required.")]);
        }

        if (!string.IsNullOrWhiteSpace(MatchValuePointer) && !SchemaIdentifierConfig.TryParsePointerSegments(MatchValuePointer, out _))
        {
            return Error.Validation(
                ErrorCodes.SchemaInvalidIdentifierConfig,
                new { Message = $"Indirect identifier matchValuePointer '{MatchValuePointer}' is not a valid JSON Pointer." },
                [new ValidationError($"{prefix}.matchValuePointer", $"Invalid matchValuePointer '{MatchValuePointer}'.")]);
        }

        var hasFallback = !string.IsNullOrWhiteSpace(FallbackMatchProperty) && !string.IsNullOrWhiteSpace(FallbackMatchValue);
        if (string.IsNullOrWhiteSpace(MatchValuePointer) && !hasFallback)
        {
            return Error.Validation(
                ErrorCodes.SchemaInvalidIdentifierConfig,
                new { Message = "Indirect identifier lookup must specify either matchValuePointer or both fallbackMatchProperty and fallbackMatchValue." },
                [new ValidationError(prefix, "Either matchValuePointer or fallbackMatchProperty + fallbackMatchValue is required.")]);
        }

        return Result.Success();
    }

    private static string NormalisePointer(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("$.", StringComparison.Ordinal))
        {
            return "/" + trimmed[2..].Replace('.', '/').TrimStart('/');
        }

        return trimmed.StartsWith('/') ? trimmed : "/" + trimmed.Replace('.', '/').TrimStart('/');
    }
}
