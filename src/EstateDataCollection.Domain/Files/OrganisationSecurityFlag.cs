namespace EstateDataCollection.Domain.Files;

/// <summary>
/// Append-only malware/security incident record stored under
/// <c>organisations/security-flags/{orgKey}/{ts}_{eventId}.json</c> (ADR 0023, ADR 0033).
/// Internal security telemetry only — never exposed on Public API responses.
/// </summary>
public sealed record OrganisationSecurityFlag
{
    public int RecordVersion { get; init; } = 1;
    public required Guid EventId { get; init; }
    public required string OrgKey { get; init; }
    public required Guid SubmissionId { get; init; }
    public required Guid FileId { get; init; }
    public required string SanitisedFileName { get; init; }
    public required string Extension { get; init; }
    public required FileScanVerdict Verdict { get; init; }
    public string? DefenderCorrelationId { get; init; }
    public IReadOnlyList<string>? MalwareNamesFound { get; init; }
    public string? QuarantineBlobName { get; init; }
    public string? UploadedByActorId { get; init; }
    public required DateTimeOffset OccurredAtUtc { get; init; }
}

/// <summary>
/// O(1) per-organisation rollup stored at <c>organisations/security-flags/{orgKey}/summary.json</c>
/// and updated with Blob ETag optimistic concurrency retries.
/// </summary>
public sealed record OrganisationSecurityFlagSummary
{
    public int SummaryVersion { get; init; } = 1;
    public required string OrgKey { get; init; }
    public int TotalIncidents { get; init; }
    public DateTimeOffset FirstIncidentAtUtc { get; init; }
    public DateTimeOffset LastIncidentAtUtc { get; init; }
    public Guid LastEventId { get; init; }
    public Guid LastSubmissionId { get; init; }
    public Guid LastFileId { get; init; }
    public IReadOnlyList<string> RecentMalwareNames { get; init; } = [];
}
