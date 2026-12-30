using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Declarative binding between an embedded payload attachment/evidence array (e.g. <c>/evidence</c>,
/// <c>/attachments</c>, <c>/photos</c>) and the platform's uploaded file envelopes (<c>ambient.files.byId</c>).
/// Works identically for any schema with <see cref="SchemaFilePolicy.Enabled"/> set to true.
/// </summary>
public sealed record FileManifestBinding
{
    public required string ArrayPointer { get; init; }
    public required string FileIdProperty { get; init; }
    public string? Sha256Property { get; init; }
    public string? CategoryProperty { get; init; }
    public bool RequireReadyOnFinalise { get; init; } = true;

    public FileManifestBinding Normalise()
    {
        var pointer = ArrayPointer?.Trim() ?? string.Empty;
        if (pointer.StartsWith("$.", StringComparison.Ordinal))
        {
            pointer = "/" + pointer[2..].Replace('.', '/').TrimStart('/');
        }
        else if (!string.IsNullOrEmpty(pointer) && !pointer.StartsWith('/'))
        {
            pointer = "/" + pointer.Replace('.', '/').TrimStart('/');
        }

        return this with
        {
            ArrayPointer = pointer,
            FileIdProperty = FileIdProperty?.Trim() ?? string.Empty,
            Sha256Property = string.IsNullOrWhiteSpace(Sha256Property) ? null : Sha256Property.Trim(),
            CategoryProperty = string.IsNullOrWhiteSpace(CategoryProperty) ? null : CategoryProperty.Trim()
        };
    }

    public Result ValidateDefinition(string prefix = "filePolicy.manifestBinding")
    {
        var errors = new List<ValidationError>();
        if (string.IsNullOrWhiteSpace(ArrayPointer) || !SchemaIdentifierConfig.TryParsePointerSegments(ArrayPointer, out _))
        {
            errors.Add(new ValidationError($"{prefix}.arrayPointer", $"Manifest binding arrayPointer '{ArrayPointer}' is not a valid JSON Pointer."));
        }

        if (string.IsNullOrWhiteSpace(FileIdProperty))
        {
            errors.Add(new ValidationError($"{prefix}.fileIdProperty", "Manifest binding fileIdProperty is required."));
        }

        return errors.Count > 0
            ? Error.Validation(ErrorCodes.SchemaVerificationFailed, errors: errors)
            : Result.Success();
    }
}
