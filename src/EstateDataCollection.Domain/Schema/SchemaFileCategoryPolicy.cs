namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Per-category attachment policy nested under <see cref="SchemaFilePolicy.Categories"/>.
/// Allows schemas to classify attachments (for example, <c>site-photo</c>, <c>floor-plan</c>, <c>asbestos-report</c>)
/// with optional narrower extensions and per-category size/count limits.
/// </summary>
public sealed record SchemaFileCategoryPolicy
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<string>? AllowedExtensions { get; init; }
    public int? MaxFileSizeMb { get; init; }
    public int? MaxFiles { get; init; }
    public int? MinFiles { get; init; }
    public bool Required { get; init; }

    public SchemaFileCategoryPolicy Normalise()
    {
        var normalisedExtensions = AllowedExtensions is { Count: > 0 }
            ? AllowedExtensions
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Select(NormaliseExtension)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : null;

        return this with
        {
            Name = Name.Trim(),
            Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
            AllowedExtensions = normalisedExtensions is { Length: > 0 } ? normalisedExtensions : null
        };
    }

    public static string NormaliseExtension(string extension)
    {
        var trimmed = extension.Trim().ToLowerInvariant();
        return trimmed.StartsWith('.') ? trimmed : $".{trimmed}";
    }
}
