namespace EstateDataCollection.Application.Workflow.Engine.Models;

/// <summary>
/// Declarative suspension request returned by a workflow step when execution must pause
/// awaiting an external background service or event (ADR 0031).
/// </summary>
public sealed record WorkflowSuspensionRequest(
    string WaitingForEvent,
    string CorrelationKey,
    string? ResumeAtStepId = null,
    string? EntityType = null,
    IReadOnlyDictionary<string, string>? EntityRef = null,
    DateTimeOffset? ExpiresAtUtc = null,
    string? Reason = null);
