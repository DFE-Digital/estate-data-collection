using System.Text.Json.Serialization;

namespace EstateDataCollection.Domain.Workflow;

[JsonConverter(typeof(JsonStringEnumConverter<WorkflowOutboxStatus>))]
public enum WorkflowOutboxStatus
{
    Pending = 0,
    Dispatched = 1,
    DeadLettered = 2
}

/// <summary>
/// Durable outbox entry guaranteeing at-least-once replay for post-commit workflow events
/// (<c>SubmissionFinalisedEvent</c>, <c>FilePromotedEvent</c>) and asynchronous index projections
/// (<c>IdentifierIndexUpsert</c>) when transient dispatch or storage errors occur (ADR 0036).
/// </summary>
public sealed record WorkflowOutboxEntry
{
    public const int DefaultMaxAttempts = 5;

    public required Guid EntryId { get; init; }
    public required string EventType { get; init; }
    public required string PayloadJson { get; init; }
    public Guid? SubmissionId { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset NextAttemptAtUtc { get; init; }
    public int AttemptCount { get; init; }
    public WorkflowOutboxStatus Status { get; init; } = WorkflowOutboxStatus.Pending;
    public string? LastError { get; init; }
    public DateTimeOffset? DispatchedAtUtc { get; init; }

    public static WorkflowOutboxEntry CreatePending(
        string eventType,
        string payloadJson,
        DateTimeOffset utcNow,
        Guid? submissionId = null,
        string? initialError = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);

        return new WorkflowOutboxEntry
        {
            EntryId = Guid.CreateVersion7(),
            EventType = eventType.Trim(),
            PayloadJson = payloadJson,
            SubmissionId = submissionId,
            CreatedAtUtc = utcNow,
            NextAttemptAtUtc = utcNow,
            AttemptCount = 0,
            Status = WorkflowOutboxStatus.Pending,
            LastError = initialError
        };
    }

    public WorkflowOutboxEntry MarkDispatched(DateTimeOffset utcNow) =>
        this with
        {
            Status = WorkflowOutboxStatus.Dispatched,
            AttemptCount = AttemptCount + 1,
            DispatchedAtUtc = utcNow,
            LastError = null
        };

    public WorkflowOutboxEntry MarkAttemptFailed(DateTimeOffset utcNow, string error, int maxAttempts = DefaultMaxAttempts)
    {
        var nextCount = AttemptCount + 1;
        var deadLetter = nextCount >= Math.Max(1, maxAttempts);
        var backoffSeconds = Math.Min(3600, (int)Math.Pow(2, Math.Min(nextCount, 10)) * 15);

        return this with
        {
            AttemptCount = nextCount,
            Status = deadLetter ? WorkflowOutboxStatus.DeadLettered : WorkflowOutboxStatus.Pending,
            NextAttemptAtUtc = deadLetter ? utcNow : utcNow.AddSeconds(backoffSeconds),
            LastError = error
        };
    }
}
