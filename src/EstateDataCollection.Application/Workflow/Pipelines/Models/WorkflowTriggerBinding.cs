namespace EstateDataCollection.Application.Workflow.Pipelines.Models;

/// <summary>
/// Declares a trigger subscription on a <see cref="WorkflowDefinition"/> (mirroring future declarative <c>on:</c> bindings).
/// </summary>
public sealed record WorkflowTriggerBinding(
    WorkflowTriggerKind Kind,
    string Name);