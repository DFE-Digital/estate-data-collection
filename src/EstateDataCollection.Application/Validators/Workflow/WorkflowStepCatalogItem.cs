using EstateDataCollection.Application.Models;
using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Validators.Workflow;

/// <summary>
/// Introspection descriptor for a registered workflow step and its effective default activation state.
/// </summary>
public sealed record WorkflowStepCatalogItem(
    string StepName,
    string ProcessName,
    WorkflowEngineDescriptor EngineDescriptor,
    bool DefaultEnabled,
    bool? InstanceDefaultOverride,
    bool EffectiveDefaultEnabled,
    Node<WorkflowStepActivationStatus> Status,
    IReadOnlyList<string>? SupportedOperations = null,
    int SchemaOptInCount = 0,
    int SchemaOptOutCount = 0);