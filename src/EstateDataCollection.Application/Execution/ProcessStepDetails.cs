using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Execution;

/// <summary>
/// Outcome metadata captured when an <see cref="ExecutionScope"/> records a process step execution.
/// </summary>
public readonly record struct ProcessStepDetails(
    SubmissionProcessOutcome Outcome = SubmissionProcessOutcome.Succeeded,
    int? ItemCount = null,
    string? Summary = null,
    string? EngineOverride = null,
    string? ErrorCode = null,
    IReadOnlyList<SubmissionAuditValidationIssue>? Errors = null);
