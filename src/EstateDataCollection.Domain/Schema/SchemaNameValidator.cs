using System.Text.RegularExpressions;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Strict allowlist validator for schema/contract names used in routes, cache keys, Blob Storage paths,
/// and local filesystem reference-data directories (prevents path traversal and cross-schema overwrite).
/// </summary>
public static partial class SchemaNameValidator
{
    public const int MaxLength = 128;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeSchemaNameRegex();

    public static bool IsValid(string? schemaName)
    {
        if (string.IsNullOrWhiteSpace(schemaName))
        {
            return false;
        }

        var trimmed = schemaName.Trim();
        if (trimmed.Length > MaxLength)
        {
            return false;
        }

        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\') ||
            trimmed.Contains('%'))
        {
            return false;
        }

        return SafeSchemaNameRegex().IsMatch(trimmed);
    }

    public static Result<string> Validate(string? schemaName, string fieldName = "schemaName")
    {
        if (!IsValid(schemaName))
        {
            return Error.Validation(
                ErrorCodes.SchemaInvalidSchedule,
                $"Schema name '{schemaName}' contains invalid characters. Allowed characters: letters, digits, '.', '_', '-' (max {MaxLength} chars, no path separators or '..').",
                [new ValidationError(fieldName, $"Invalid schema name '{schemaName}'. Must match ^[A-Za-z0-9][A-Za-z0-9._-]{{0,127}}$ without '..'.")]);
        }

        return schemaName!.Trim();
    }
}
