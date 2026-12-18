using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Pipelines;

/// <summary>
/// Built-in direct triage pipeline executed when Microsoft Defender reports <c>NotScanned</c>, <c>Error</c>,
/// or an unrecognised verdict. Unconditionally deletes the Landing blob so unscanned bytes never linger.
/// </summary>
public sealed class FileScanFailedTriagePipeline : IBuiltInPipeline
{
    public string Name => PipelineNames.FileScanFailedTriage;

    public WorkflowPipelineDomain Domain => WorkflowPipelineDomain.FileTriage;

    public WorkflowExecutionMode Mode => WorkflowExecutionMode.Direct;

    public WorkflowOperationKind? OperationKind => WorkflowOperationKind.FileTriage;

    public WorkflowErrorPolicy ErrorPolicy => WorkflowErrorPolicy.Soft;

    public IReadOnlyList<WorkflowTriggerBinding> Triggers { get; } =
    [
        WorkflowTriggerBinding.ForEvent<FileScanFailedEvent>()
    ];

    public IReadOnlyList<WorkflowStepBinding> Steps { get; } =
    [
        new(WorkflowStepIds.FileLandingCleanup, RunCondition: WorkflowStepCondition.Always, Required: true)
    ];
}
