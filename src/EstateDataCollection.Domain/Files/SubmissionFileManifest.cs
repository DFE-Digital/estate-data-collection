namespace EstateDataCollection.Domain.Files;

/// <summary>
/// Frozen submission attachment manifest written at <c>processed/{bundlePrefix}manifest.json</c>
/// during finalisation promotion. Lists clean promoted files alongside safe, redacted rejected-file entries
/// (zero malware names, quarantine paths, or internal storage identifiers).
/// </summary>
public sealed record SubmissionFileManifest
{
    public int ManifestVersion { get; init; } = 1;
    public required Guid SubmissionId { get; init; }
    public required string SchemaName { get; init; }
    public required int SchemaVersion { get; init; }
    public required DateTimeOffset FinalisedAtUtc { get; init; }
    public IReadOnlyList<PromotedSubmissionFileEntry> Files { get; init; } = [];
    public IReadOnlyList<RedactedRejectedFileEntry> RejectedFiles { get; init; } = [];
}

public sealed record PromotedSubmissionFileEntry
{
    public required Guid FileId { get; init; }
    public required string FileName { get; init; }
    public required string Extension { get; init; }
    public required string ContentType { get; init; }
    public required long ActualSizeBytes { get; init; }
    public required string Sha256 { get; init; }
    public required string RelativePath { get; init; }
    public string? Category { get; init; }
    public IReadOnlyDictionary<string, string>? ClientMetadata { get; init; }
    public FileExtractedMetadata? ExtractedMetadata { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? ReadyAtUtc { get; init; }
    public DateTimeOffset PromotedAtUtc { get; init; }
}

public sealed record RedactedRejectedFileEntry
{
    public required Guid FileId { get; init; }
    public required string FileName { get; init; }
    public required SubmissionFileStatus Status { get; init; }
    public string? Category { get; init; }
    public FilePublicFailureCode? FailureCode { get; init; }
    public string? FailureReason { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? BinaryDeletedAtUtc { get; init; }
}
