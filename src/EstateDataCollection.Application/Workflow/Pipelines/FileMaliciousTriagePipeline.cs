using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Pipelines;

/// <summary>
/// Built-in direct triage pipeline executed when Microsoft Defender reports a <c>Malicious</c> verdict.
/// Optionally copies the binary to Landing quarantine (only when <c>Blob:Landing:QuarantineContainerName</c>
/// is configured), unconditionally deletes the Landing blob, and appends an immutable organisation security flag.
/// </summary>
public sealed class FileMaliciousTriagePipeline : IBuiltInPipeline
{
    public string Name => PipelineNames.FileMaliciousTriage;

    public WorkflowPipelineDomain Domain => WorkflowPipelineDomain.FileTriage;

    public WorkflowExecutionMode Mode => WorkflowExecutionMode.Direct;

    public WorkflowOperationKind? OperationKind => WorkflowOperationKind.FileTriage;

    public WorkflowErrorPolicy ErrorPolicy => WorkflowErrorPolicy.Soft;

    public IReadOnlyList<WorkflowTriggerBinding> Triggers { get; } =
    [
        WorkflowTriggerBinding.ForEvent<FileScanMaliciousEvent>()
    ];

    public IReadOnlyList<WorkflowStepBinding> Steps { get; } =
    [
        new(WorkflowStepIds.FileMaliciousQuarantine, RunCondition: WorkflowStepCondition.Always, Required: false),
        new(WorkflowStepIds.FileLandingCleanup, RunCondition: WorkflowStepCondition.Always, Required: true),
        new(WorkflowStepIds.OrgSecurityFlagRecording, RunCondition: WorkflowStepCondition.Always, Required: false)
    ];
}
