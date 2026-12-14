using EstateDataCollection.Application.Models;
using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Validators.Workflow;

/// <summary>
/// Introspection descriptor combining a registered engine with its category and effective status.
/// </summary>
public sealed record WorkflowEngineStatusDescriptor(
    WorkflowEngineDescriptor Descriptor,
    string Category,
    string? StepAddress,
    bool IsDefaultEngine,
    bool EffectiveEnabled,
    Node<WorkflowStepActivationStatus> Status);