using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Catalog;

/// <summary>
/// Introspection descriptor for a registered trigger-driven workflow pipeline definition.
/// </summary>
public sealed record WorkflowPipelineDescriptor(
    string Name,
    Node<WorkflowExecutionMode> Mode,
    IReadOnlyList<WorkflowTriggerDescriptor> Triggers,
    IReadOnlyList<WorkflowPipelineStepInfo> Steps,
    Node<WorkflowOperationKind>? OperationKind = null,
    Node<WorkflowErrorPolicy>? ErrorPolicy = null,
    Node<WorkflowPipelineDomain>? Domain = null,
    IReadOnlyList<WorkflowContinuationBinding>? Continuations = null);
