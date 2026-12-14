using EstateDataCollection.Application.Workflow.Pipelines.Models;

namespace EstateDataCollection.Application.Workflow.Dispatch.Models;

/// <summary>
/// Event envelope raised by an endpoint, event handler, or use case to trigger subscribed queued pipelines.
/// </summary>
public sealed record PipelineEvent(
    string EventName,
    WorkflowTriggerKind TriggerKind = WorkflowTriggerKind.Event,
    string? PayloadJson = null,
    Guid? SubmissionId = null,
    IReadOnlyDictionary<string, string>? ScopeContext = null);