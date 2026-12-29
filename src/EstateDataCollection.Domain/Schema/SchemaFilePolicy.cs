using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Per-schema binary attachment policy persisted on <see cref="SchemaMetadata"/> and parsed from ODCS
/// <c>customProperties</c> (<c>filePolicy</c>) or Admin API DTOs (ADR 0023, ADR 0032, ADR 0033).
/// Subject to monotonic platform policy ceilings ("schemas can only tighten, never weaken").
/// </summary>
public sealed record SchemaFilePolicy
{
    public bool Enabled { get; init; }
    public IReadOnlyList<string>? AllowedExtensions { get; init; }
    public int? MaxFileSizeMb { get; init; }
    public int? MaxSubmissionTotalSizeMb { get; init; }
    public int? MaxFilesPerSubmission { get; init; }
    public RejectedFileFinalisationPolicy? UnsafeFileFinalisationPolicy { get; init; }
    public RejectedFileFinalisationPolicy? InvalidFileFinalisationPolicy { get; init; }
    public bool ExtractGpsCoordinates { get; init; }
    public IReadOnlyList<SchemaFileCategoryPolicy>? Categories { get; init; }

    /// <summary>
    /// Optional declarative binding mapping an embedded attachment/evidence array in the JSON payload
    /// (e.g. <c>/evidence</c> or <c>/attachments</c>) to uploaded file envelopes in <c>ambient.files.byId</c>.
    /// </summary>
    public FileManifestBinding? ManifestBinding { get; init; }

    public SchemaFilePolicy Normalise()
    {
        var normalisedExtensions = AllowedExtensions is { Count: > 0 }
            ? AllowedExtensions
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Select(SchemaFileCategoryPolicy.NormaliseExtension)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : null;

        var normalisedCategories = Categories is { Count: > 0 }
            ? Categories
                .Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Name))
                .Select(c => c.Normalise())
                .ToArray()
            : null;

        return this with
        {
            AllowedExtensions = normalisedExtensions is { Length: > 0 } ? normalisedExtensions : null,
            Categories = normalisedCategories is { Length: > 0 } ? normalisedCategories : null,
            ManifestBinding = ManifestBinding?.Normalise()
        };
    }

    public Result ValidateDefinition()
    {
        var errors = new List<ValidationError>();

        if (MaxFileSizeMb.HasValue && MaxFileSizeMb.Value <= 0)
        {
            errors.Add(new ValidationError(
                "filePolicy.maxFileSizeMb",
                "filePolicy.maxFileSizeMb must be greater than 0."));
        }

        if (MaxSubmissionTotalSizeMb.HasValue && MaxSubmissionTotalSizeMb.Value <= 0)
        {
            errors.Add(new ValidationError(
                "filePolicy.maxSubmissionTotalSizeMb",
                "filePolicy.maxSubmissionTotalSizeMb must be greater than 0."));
        }

        if (MaxFileSizeMb.HasValue &&
            MaxSubmissionTotalSizeMb.HasValue &&
            MaxFileSizeMb.Value > MaxSubmissionTotalSizeMb.Value)
        {
            errors.Add(new ValidationError(
                "filePolicy.maxFileSizeMb",
                "filePolicy.maxFileSizeMb cannot exceed filePolicy.maxSubmissionTotalSizeMb."));
        }

        if (MaxFilesPerSubmission.HasValue && MaxFilesPerSubmission.Value <= 0)
        {
            errors.Add(new ValidationError(
                "filePolicy.maxFilesPerSubmission",
                "filePolicy.maxFilesPerSubmission must be greater than 0."));
        }

        if (UnsafeFileFinalisationPolicy.HasValue && !Enum.IsDefined(UnsafeFileFinalisationPolicy.Value))
        {
            errors.Add(new ValidationError(
                "filePolicy.unsafeFileFinalisationPolicy",
                $"Unknown unsafeFileFinalisationPolicy value '{UnsafeFileFinalisationPolicy.Value}'."));
        }

        if (InvalidFileFinalisationPolicy.HasValue && !Enum.IsDefined(InvalidFileFinalisationPolicy.Value))
        {
            errors.Add(new ValidationError(
                "filePolicy.invalidFileFinalisationPolicy",
                $"Unknown invalidFileFinalisationPolicy value '{InvalidFileFinalisationPolicy.Value}'."));
        }

        if (AllowedExtensions is { Count: > 0 })
        {
            foreach (var rawExt in AllowedExtensions)
            {
                if (string.IsNullOrWhiteSpace(rawExt))
                {
                    errors.Add(new ValidationError(
                        "filePolicy.allowedExtensions",
                        "filePolicy.allowedExtensions cannot contain blank entries."));
                    continue;
                }

                var normalised = SchemaFileCategoryPolicy.NormaliseExtension(rawExt);
                if (normalised.Length < 2 || normalised.Contains('/') || normalised.Contains('\\') || normalised.Contains('*'))
                {
                    errors.Add(new ValidationError(
                        "filePolicy.allowedExtensions",
                        $"filePolicy.allowedExtensions entry '{rawExt}' is not a valid file extension."));
                }
            }
        }

        if (Categories is { Count: > 0 })
        {
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < Categories.Count; i++)
            {
                var category = Categories[i];
                var prefix = $"filePolicy.categories[{i}]";

                if (category is null || string.IsNullOrWhiteSpace(category.Name))
                {
                    errors.Add(new ValidationError($"{prefix}.name", "Category name is required."));
                    continue;
                }

                var trimmedName = category.Name.Trim();
                if (!seenNames.Add(trimmedName))
                {
                    errors.Add(new ValidationError($"{prefix}.name", $"Duplicate file category '{trimmedName}'."));
                }

                if (category.MaxFileSizeMb.HasValue && category.MaxFileSizeMb.Value <= 0)
                {
                    errors.Add(new ValidationError($"{prefix}.maxFileSizeMb", "Category maxFileSizeMb must be greater than 0."));
                }

                if (category.MaxFiles.HasValue && category.MaxFiles.Value <= 0)
                {
                    errors.Add(new ValidationError($"{prefix}.maxFiles", "Category maxFiles must be greater than 0."));
                }

                if (category.MinFiles.HasValue && category.MinFiles.Value < 0)
                {
                    errors.Add(new ValidationError($"{prefix}.minFiles", "Category minFiles cannot be negative."));
                }

                if (category.MinFiles.HasValue && category.MaxFiles.HasValue && category.MinFiles.Value > category.MaxFiles.Value)
                {
                    errors.Add(new ValidationError($"{prefix}.minFiles", "Category minFiles cannot exceed category maxFiles."));
                }
            }
        }

        if (ManifestBinding is not null)
        {
            var bindingRes = ManifestBinding.ValidateDefinition();
            if (bindingRes.IsFailure)
            {
                errors.AddRange(bindingRes.Error.ValidationErrors);
            }
        }

        return errors.Count > 0
            ? Error.Validation(ErrorCodes.SchemaVerificationFailed, errors: errors)
            : Result.Success();
    }

    public SchemaFilePolicy DeepClone()
    {
        return this with
        {
            AllowedExtensions = AllowedExtensions?.ToArray(),
            Categories = Categories is null
                ? null
                : Categories
                    .Select(c => c with
                    {
                        AllowedExtensions = c.AllowedExtensions?.ToArray()
                    })
                    .ToArray(),
            ManifestBinding = ManifestBinding is null ? null : ManifestBinding with { }
        };
    }
}
