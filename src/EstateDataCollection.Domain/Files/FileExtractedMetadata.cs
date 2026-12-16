namespace EstateDataCollection.Domain.Files;

/// <summary>
/// Strict typed structural metadata extracted during optional post-scan inspection (Phase 2).
/// Excludes arbitrary raw EXIF/XMP comment dumps; GPS coordinates are populated only under the dual opt-in gate.
/// </summary>
public sealed record FileExtractedMetadata
{
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string? Orientation { get; init; }
    public int? PageCount { get; init; }
    public bool? IsEncrypted { get; init; }
    public bool? HasDigitalSignature { get; init; }
    public string? CameraMake { get; init; }
    public string? CameraModel { get; init; }
    public DateTimeOffset? CapturedAtUtc { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
}
