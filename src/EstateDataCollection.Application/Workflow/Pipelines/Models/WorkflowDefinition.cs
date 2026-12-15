using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Pipelines.Models;

/// <summary>
/// Pure immutable definition of a named workflow pipeline, its execution mode, trigger bindings,
/// ordered steps, declarative error policy, domain grouping, and optional async continuation links.
/// </summary>
public sealed record WorkflowDefinition(
    string Name,
    WorkflowExecutionMode Mode,
    IReadOnlyList<WorkflowTriggerBinding> Triggers,
    IReadOnlyList<WorkflowStepBinding> Steps,
    WorkflowOperationKind? OperationKind = null,
    WorkflowErrorPolicy ErrorPolicy = WorkflowErrorPolicy.Hard,
    WorkflowPipelineDomain Domain = WorkflowPipelineDomain.SubmissionPayload,
    IReadOnlyList<WorkflowContinuationBinding>? Continuations = null);
