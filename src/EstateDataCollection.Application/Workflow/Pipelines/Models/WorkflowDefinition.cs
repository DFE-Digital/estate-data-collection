using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Models;

namespace EstateDataCollection.Application.Workflow.Pipelines.Models;

/// <summary>
/// Pure immutable definition of a named workflow pipeline, its execution mode, trigger bindings,
/// ordered steps, and declarative error policy.
/// </summary>
public sealed record WorkflowDefinition(
    string Name,
    WorkflowExecutionMode Mode,
    IReadOnlyList<WorkflowTriggerBinding> Triggers,
    IReadOnlyList<WorkflowStepBinding> Steps,
    WorkflowOperationKind? OperationKind = null,
    WorkflowErrorPolicy ErrorPolicy = WorkflowErrorPolicy.Hard);
