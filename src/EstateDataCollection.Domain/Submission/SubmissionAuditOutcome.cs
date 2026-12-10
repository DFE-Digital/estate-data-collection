namespace EstateDataCollection.Domain.Submission;

public sealed record SubmissionAuditOutcome
{
    public SubmissionAuditOutcomeStatus Status { get; init; } = SubmissionAuditOutcomeStatus.Unknown;
    public int HttpStatus { get; init; }
    public string? ErrorCode { get; init; }
    public string? Message { get; init; }
    public int ValidationErrorCount { get; init; }
    public IReadOnlyList<SubmissionAuditValidationIssue>? ValidationErrors { get; init; }
}