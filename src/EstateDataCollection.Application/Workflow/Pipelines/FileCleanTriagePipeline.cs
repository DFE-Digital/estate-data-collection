using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Pipelines;

/// <summary>
/// Built-in direct triage pipeline executed when Microsoft Defender reports <c>No threats found</c>.
/// Verifies stream integrity &amp; scanned ETag, runs matching <c>IFileValidator</c> plugins, and optionally
/// extracts safe structural metadata via <c>IFileInspector</c> plugins (ADR 0032, ADR 0033).
/// </summary>
public sealed class FileCleanTriagePipeline : IBuiltInPipeline
{
    public string Name => PipelineNames.FileCleanTriage;

    public WorkflowPipelineDomain Domain => WorkflowPipelineDomain.FileTriage;

    public WorkflowExecutionMode Mode => WorkflowExecutionMode.Direct;

    public WorkflowOperationKind? OperationKind => WorkflowOperationKind.FileTriage;

    public WorkflowErrorPolicy ErrorPolicy => WorkflowErrorPolicy.Hard;

    public IReadOnlyList<WorkflowTriggerBinding> Triggers { get; } =
    [
        WorkflowTriggerBinding.ForEvent<FileScanCleanEvent>()
    ];

    public IReadOnlyList<WorkflowStepBinding> Steps { get; } =
    [
        new(WorkflowStepIds.FileStreamIntegrity, Required: true),
        new(WorkflowStepIds.FileContentValidation, Required: true, DependsOnSteps: [WorkflowStepIds.FileStreamIntegrity]),
        new(
            WorkflowStepIds.FileMetadataInspection,
            RunCondition: WorkflowStepCondition.NoBlockingIssues,
            Required: false,
            DependsOnSteps: [WorkflowStepIds.FileContentValidation])
    ];
}
