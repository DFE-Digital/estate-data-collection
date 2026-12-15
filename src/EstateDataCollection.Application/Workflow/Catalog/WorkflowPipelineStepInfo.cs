using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Catalog;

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
    Node<WorkflowStepActivationStatus> Status,
    Node<WorkflowStepGovernanceTier>? GovernanceTier = null);