using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Pipelines;

/// <summary>
/// Built-in direct ingestion pipeline executed during <c>POST /api/submissions/{id}/files</c>.
/// Validates policy &amp; quotas, then suspends awaiting direct upload to Landing Storage and
/// Microsoft Defender for Storage malware scanning (ADR 0031, ADR 0032, ADR 0033).
/// </summary>
public sealed class FileUploadPreflightPipeline : IBuiltInPipeline
{
    public string Name => PipelineNames.FileUploadPreflight;

    public WorkflowPipelineDomain Domain => WorkflowPipelineDomain.FileIngestion;

    public WorkflowExecutionMode Mode => WorkflowExecutionMode.Direct;

    public WorkflowOperationKind? OperationKind => WorkflowOperationKind.FileUploadPreflight;

    public WorkflowErrorPolicy ErrorPolicy => WorkflowErrorPolicy.Hard;

    public IReadOnlyList<WorkflowTriggerBinding> Triggers { get; } =
    [
        WorkflowTriggerBinding.ForEvent<FileUploadRequestedEvent>()
    ];

    public IReadOnlyList<WorkflowStepBinding> Steps { get; } =
    [
        new(WorkflowStepIds.FilePolicyValidation, Required: true),
        new(WorkflowStepIds.FileQuotaCheck, Required: true, DependsOnSteps: [WorkflowStepIds.FilePolicyValidation]),
        new(WorkflowStepIds.FileAwaitExternalScan, Required: true, DependsOnSteps: [WorkflowStepIds.FileQuotaCheck])
    ];

    public IReadOnlyList<WorkflowContinuationBinding> Continuations { get; } =
    [
        new(
            WaitingForEvent: FileAwaitExternalScanWorkflowStep.WaitingEventName,
            TargetPipelines:
            [
                PipelineNames.FileCleanTriage,
                PipelineNames.FileMaliciousTriage,
                PipelineNames.FileScanFailedTriage
            ],
            Description: "Continues into clean, malicious, or scan-failed file triage pipelines upon Microsoft Defender for Storage Event Grid verdict.")
    ];
}
