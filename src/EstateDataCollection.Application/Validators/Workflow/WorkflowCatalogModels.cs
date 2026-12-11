using EstateDataCollection.Application.Abstraction;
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

/// <summary>
/// Introspection descriptor for a registered workflow pipeline definition for a given operation kind.
/// </summary>
public sealed record WorkflowPipelineDescriptor(
    string PipelineKey,
    Node<WorkflowOperationKind> OperationKind,
    IReadOnlyList<WorkflowPipelineStepInfo> Steps);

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

/// <summary>
/// Summary of a schema version that declares a custom pipeline key or workflow step overrides.
/// </summary>
public sealed record SchemaWorkflowOverrideSummary(
    string SchemaName,
    int Version,
    Node<SchemaLifecycleState> LifecycleState,
    string PipelineKey,
    IReadOnlyDictionary<string, bool> StepOverrides);
