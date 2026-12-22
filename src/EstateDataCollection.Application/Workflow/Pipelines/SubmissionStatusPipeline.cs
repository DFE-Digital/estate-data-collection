using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;

namespace EstateDataCollection.Application.Workflow.Pipelines;

/// <summary>
/// Built-in direct validation pipeline executed for read-only submission status, readiness checks,
/// and Admin UI submission detail inspection.
/// Uses the same ordered steps as <see cref="SubmissionFinalisePipeline"/> by default while declaring a
/// <see cref="WorkflowErrorPolicy.Soft"/> error posture and a dedicated <see cref="WorkflowOperationKind.SubmissionStatus"/>
/// stage so step policies and rules can target status checks independently.
/// </summary>
public sealed class SubmissionStatusPipeline : IBuiltInPipeline
{
    public string Name => PipelineNames.SubmissionStatus;

    public WorkflowExecutionMode Mode => WorkflowExecutionMode.Direct;

    public WorkflowOperationKind? OperationKind => WorkflowOperationKind.SubmissionStatus;

    public WorkflowErrorPolicy ErrorPolicy => WorkflowErrorPolicy.Soft;

    public IReadOnlyList<WorkflowTriggerBinding> Triggers { get; } =
    [
        WorkflowTriggerBinding.ForEvent<SubmissionStatusCheckingEvent>()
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
