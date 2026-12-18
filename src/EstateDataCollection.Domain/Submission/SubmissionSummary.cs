namespace EstateDataCollection.Domain.Submission;

public sealed record SubmissionSummary(
    Guid SubmissionId,
    string SchemaName,
    int SchemaVersion,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? FinalisedAtUtc,
    DateTimeOffset LastActivityAtUtc,
    bool IsFinalised,
    SubmissionLifecycleState LifecycleState,
    string? IdentifierType,
    string? IdentifierValue,
    bool HasDraftPayload,
    int DraftCount,
    DateTimeOffset? LastDraftAtUtc,
    int AuditEventCount,
    string? LastAuditAction,
    SubmissionAuditOutcomeStatus? LastAuditOutcome,
    int? LastAuditHttpStatus,
    DateTimeOffset? LastAuditAtUtc,
    int FileCount = 0,
    int UnsafeOrFailedFileCount = 0,
    long TotalFileBytes = 0);
