using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Steps;

/// <summary>
/// <see cref="WorkflowStepGovernanceTier.PlatformGoverned"/> malicious-triage step that copies a malicious
/// landing blob server-side into the forensic <c>quarantine</c> container ONLY when
/// <c>Blob:Landing:QuarantineContainerName</c> is configured (<see cref="ILandingBlobStore.IsQuarantineConfigured"/>).
/// Otherwise skips cleanly in <see cref="CanRun"/> so the landing blob is simply deleted.
/// </summary>
public sealed class FileMaliciousQuarantineWorkflowStep(
    ILandingBlobStore landingBlobStore
) : WorkflowStepBase
{
    public const string Address = "file-malicious-quarantine";

    private static readonly IReadOnlySet<WorkflowOperationKind> SupportedOps =
        new HashSet<WorkflowOperationKind> { WorkflowOperationKind.FileTriage };

    public static WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Address,
        DisplayName: "File Malicious Forensic Quarantine",
        Kind: ValidationEngineKinds.FileTriage,
        Description: "Copies Defender-flagged malicious blobs server-side into the Landing quarantine container when Blob:Landing:QuarantineContainerName is configured.");

    public override string StepName => Address;

    public override bool DefaultEnabled => true;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.PlatformGoverned;

    public override IReadOnlySet<WorkflowOperationKind>? SupportedOperations => SupportedOps;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.FileMaliciousQuarantine;

    public override WorkflowEngineDescriptor EngineDescriptor => Descriptor;

    public override StepRunDecision CanRun(WorkflowContext context, WorkflowStepExecutionContext stepContext)
    {
        var baseDecision = base.CanRun(context, stepContext);
        if (!baseDecision.Allowed)
        {
            return baseDecision;
        }

        if (!landingBlobStore.IsQuarantineConfigured)
        {
            return StepRunDecision.Skip(
                "Quarantine container is not configured (Blob:Landing:QuarantineContainerName is empty); skipping forensic quarantine copy.",
                recordTrace: true,
                countsAsFailure: false);
        }

        return StepRunDecision.Allow();
    }

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var triage = context.GetRequiredItem<FileTriageContextItem>();
        var envelope = triage.Envelope;
        var landingBlobName = envelope.LandingBlobName
                              ?? landingBlobStore.BuildLandingBlobName(envelope.SubmissionId, envelope.FileId);

        var copyResult = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.QuarantineFileBinary,
            () => landingBlobStore.CopyToQuarantineAsync(
                landingBlobName,
                envelope.OwnerOrgKey,
                envelope.SubmissionId,
                envelope.FileId,
                cancellationToken),
            quarantinePath => new ProcessStepDetails(
                ItemCount: string.IsNullOrWhiteSpace(quarantinePath) ? 0 : 1,
                Summary: string.IsNullOrWhiteSpace(quarantinePath)
                    ? "Landing blob no longer present for quarantine copy."
                    : $"Quarantined malicious blob to '{quarantinePath}'."),
            err => new ProcessStepDetails(
                SubmissionProcessOutcome.Failed,
                ItemCount: 1,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            runtimeAddress: stepContext.RuntimeAddress);

        if (copyResult.IsFailure)
        {
            // Soft failure: never block unconditional landing deletion or security-flag recording.
            return new WorkflowStepOutcome(
                Succeeded: false,
                HaltPipeline: false,
                Summary: $"Forensic quarantine copy failed (continuing to unconditional landing deletion): {copyResult.Error.Description ?? copyResult.Error.Code}",
                ItemsEvaluated: 1,
                ViolationCount: 1);
        }

        triage.QuarantineBlobName = copyResult.Value;

        return new WorkflowStepOutcome(
            Succeeded: true,
            Summary: string.IsNullOrWhiteSpace(copyResult.Value)
                ? "Landing blob was absent; nothing copied to quarantine."
                : $"Copied malicious blob to quarantine '{copyResult.Value}'.",
            ItemsEvaluated: 1);
    }
}
