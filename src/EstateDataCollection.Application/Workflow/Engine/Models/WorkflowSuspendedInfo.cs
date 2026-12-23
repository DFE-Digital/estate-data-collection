using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Engine.Models;

/// <summary>
/// Outcome metadata for a workflow pipeline paused while awaiting an external background service or event (ADR 0031).
/// </summary>
public sealed record WorkflowSuspendedInfo(
    DateTimeOffset SuspendedAtUtc,
    string WaitingForEvent,
    string CorrelationKey,
    string SuspendedStepId,
    string RuntimeAddress,
    string? ResumeAtStepId = null,
    string? EntityType = null,
    IReadOnlyDictionary<string, string>? EntityRef = null,
    DateTimeOffset? ExpiresAtUtc = null,
    string? Reason = null,
    string? Summary = null
) : IWorkflowInfoState
{
    public WorkflowRunStatus Status => WorkflowRunStatus.Suspended;

    public DateTimeOffset OccurredAtUtc => SuspendedAtUtc;
}
