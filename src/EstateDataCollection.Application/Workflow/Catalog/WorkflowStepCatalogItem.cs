using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Workflow.Catalog;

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
    IReadOnlyList<Node<WorkflowOperationKind>>? SupportedOperations = null,
    int SchemaOptInCount = 0,
    int SchemaOptOutCount = 0);