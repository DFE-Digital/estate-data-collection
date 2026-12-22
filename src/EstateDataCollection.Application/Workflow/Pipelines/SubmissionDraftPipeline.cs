using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;

namespace EstateDataCollection.Application.Workflow.Pipelines;

/// <summary>
/// Built-in direct validation pipeline executed when incremental draft submission payloads are uploaded and merged.
/// </summary>
public sealed class SubmissionDraftPipeline : IBuiltInPipeline
{
    public string Name => PipelineNames.SubmissionDraft;

    public WorkflowExecutionMode Mode => WorkflowExecutionMode.Direct;

    public WorkflowOperationKind? OperationKind => WorkflowOperationKind.SubmissionDraft;

    public WorkflowErrorPolicy ErrorPolicy => WorkflowErrorPolicy.Soft;

    public IReadOnlyList<WorkflowTriggerBinding> Triggers { get; } =
    [
        WorkflowTriggerBinding.ForEvent<SubmissionDraftValidatingEvent>()
    ];

    public IReadOnlyList<WorkflowStepBinding> Steps { get; } =
    [
        new(WorkflowStepIds.JsonSchema),
        new(WorkflowStepIds.IdentifierExtraction),
        new(WorkflowStepIds.IdentifierAccessCheck, Required: false, DependsOnSteps: [WorkflowStepIds.IdentifierExtraction]),
        new(WorkflowStepIds.PayloadEntityEnrichment, Required: false),
        new(WorkflowStepIds.CrossSubmissionEnrichment, Required: false),
        new(WorkflowStepIds.ReferenceDataEnrichment, Required: false),
        new(WorkflowStepIds.CdeViewEnrichment, Required: false),
        new(WorkflowStepIds.SubmissionFilesEnrichment, Required: false),
        new(WorkflowStepIds.QualityRules,
            RunCondition: WorkflowStepCondition.NoCriticalIssues,
            DependsOnSteps: [WorkflowStepIds.JsonSchema])
    ];
}
