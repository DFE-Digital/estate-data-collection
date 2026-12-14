using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Validators.Workflow;

/// <summary>
/// Introspection descriptor for a single ordered step binding inside a registered workflow pipeline.
/// </summary>
public sealed record WorkflowPipelineStepInfo(
    int Order,
    string StepId,
    string RuntimeAddress,
    string? DisplayName,
    string? ProcessName,
    bool BindingEnabled,
    bool Required,
    bool IsRegistered,
    Node<WorkflowStepCondition> RunCondition,
    IReadOnlyList<string> DependsOnSteps,
    bool? DefaultEnabled,
    bool? EffectiveDefaultEnabled,
    Node<WorkflowStepActivationStatus> Status);