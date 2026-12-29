using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Catalog;
using EstateDataCollection.Common;

namespace EstateDataCollection.Application.UseCases.Workflow.GetWorkflowCatalog;

public sealed record GetWorkflowCatalogResult(
    IReadOnlyList<WorkflowEngineStatusDescriptor> Engines,
    IReadOnlyList<WorkflowStepCatalogItem> Steps,
    IReadOnlyList<WorkflowPipelineDescriptor> Pipelines,
    IReadOnlyList<SchemaWorkflowOverrideSummary> SchemaOverrides,
    string DefaultRuleEngine,
    Node<UnknownEngineBehavior> UnknownEngineBehavior,
    IReadOnlyList<string> EnabledRuleEngines,
    IReadOnlyDictionary<string, bool> InstanceStepDefaults,
    string? FilteredPipelineName = null,
    IReadOnlyList<string>? AvailablePipelineNames = null,
    IReadOnlyList<ContractDialectDescriptor>? Dialects = null);
