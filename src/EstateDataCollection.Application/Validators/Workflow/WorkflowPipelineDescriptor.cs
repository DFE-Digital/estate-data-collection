using EstateDataCollection.Common;

namespace EstateDataCollection.Application.Validators.Workflow;

/// <summary>
/// Introspection descriptor for a registered workflow pipeline definition for a given operation kind.
/// </summary>
public sealed record WorkflowPipelineDescriptor(
    string PipelineKey,
    Node<WorkflowOperationKind> OperationKind,
    IReadOnlyList<WorkflowPipelineStepInfo> Steps);