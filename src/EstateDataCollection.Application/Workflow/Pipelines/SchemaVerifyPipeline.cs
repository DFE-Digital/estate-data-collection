using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;

namespace EstateDataCollection.Application.Workflow.Pipelines;

/// <summary>
/// Built-in direct verification pipeline executed for candidate schema verification and regression fixture runs.
/// Runs quality rules unconditionally (<see cref="WorkflowStepCondition.Always"/>) so every rule engine reports
/// diagnostics even when structural JSON Schema checks fail.
/// </summary>
public sealed class SchemaVerifyPipeline : IBuiltInPipeline
{
    public string Name => PipelineNames.SchemaVerify;

    public WorkflowExecutionMode Mode => WorkflowExecutionMode.Direct;

    public WorkflowOperationKind? OperationKind => WorkflowOperationKind.SchemaVerify;

    public WorkflowErrorPolicy ErrorPolicy => WorkflowErrorPolicy.Soft;

    public IReadOnlyList<WorkflowTriggerBinding> Triggers { get; } =
    [
        new(WorkflowTriggerKind.Endpoint, "VerifySchema"),
        new(WorkflowTriggerKind.Event, PipelineEvents.DraftSchemaUploaded)
    ];

    public IReadOnlyList<WorkflowStepBinding> Steps { get; } =
    [
        new(WorkflowStepIds.JsonSchema),
        new(WorkflowStepIds.IdentifierExtraction),
        new(WorkflowStepIds.PayloadEntityEnrichment, Required: false),
        new(WorkflowStepIds.CrossSubmissionEnrichment, Required: false),
        new(WorkflowStepIds.ReferenceDataEnrichment, Required: false),
        new(WorkflowStepIds.CdeViewEnrichment, Required: false),
        new(WorkflowStepIds.QualityRules,
            RunCondition: WorkflowStepCondition.Always)
    ];
}
