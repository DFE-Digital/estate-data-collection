using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Catalog;

/// <summary>
/// Introspection descriptor combining a registered engine with its category and effective status.
/// </summary>
public sealed record WorkflowEngineStatusDescriptor(
    WorkflowEngineDescriptor Descriptor,
    Node<WorkflowEngineCategory> Category,
    string? StepAddress,
    bool IsDefaultEngine,
    bool EffectiveEnabled,
    Node<WorkflowStepActivationStatus> Status);