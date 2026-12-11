using EstateDataCollection.Application.Models;
using EstateDataCollection.Application.Validators.Workflow;
using EstateDataCollection.Common;

namespace EstateDataCollection.Application.UseCases.Schema.GetWorkflowCatalog;

public sealed record GetWorkflowCatalogResult(
    IReadOnlyList<WorkflowEngineStatusDescriptor> Engines,
    IReadOnlyList<WorkflowStepCatalogItem> Steps,
    IReadOnlyList<WorkflowPipelineDescriptor> Pipelines,
    IReadOnlyList<SchemaWorkflowOverrideSummary> SchemaOverrides,
    string DefaultRuleEngine,
    Node<UnknownEngineBehavior> UnknownEngineBehavior,
    IReadOnlyList<string> EnabledRuleEngines,
    IReadOnlyDictionary<string, bool> InstanceStepDefaults,
    string? FilteredPipelineKey = null,
    IReadOnlyList<string>? AvailablePipelineKeys = null);
