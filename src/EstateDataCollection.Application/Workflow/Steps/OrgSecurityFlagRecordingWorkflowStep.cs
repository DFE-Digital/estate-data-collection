using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Steps;

/// <summary>
/// <see cref="WorkflowStepGovernanceTier.PlatformGoverned"/> malicious-triage step appending an immutable
/// <see cref="OrganisationSecurityFlag"/> and updating the organisation's ETag-guarded <c>summary.json</c>
/// rollup in Core <c>organisations/security-flags/{orgKey}/</c> (ADR 0023, ADR 0032, ADR 0033).
/// </summary>
public sealed class OrgSecurityFlagRecordingWorkflowStep(
    IOrganisationSecurityFlagStore securityFlagStore
) : WorkflowStepBase
{
    public const string Address = "org-security-flag-recording";

    private static readonly IReadOnlySet<WorkflowOperationKind> SupportedOps =
        new HashSet<WorkflowOperationKind> { WorkflowOperationKind.FileTriage };

    public static WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Address,
        DisplayName: "Organisation Security Flag Recorder",
        Kind: ValidationEngineKinds.FileTriage,
        Description: "Appends immutable malware incident flags and updates per-organisation security rollups in Core Storage.");

    public override string StepName => Address;

    public override bool DefaultEnabled => true;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.PlatformGoverned;

    public override IReadOnlySet<WorkflowOperationKind>? SupportedOperations => SupportedOps;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.OrgSecurityFlagRecording;

    public override WorkflowEngineDescriptor EngineDescriptor => Descriptor;

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var triage = context.GetRequiredItem<FileTriageContextItem>();
        var envelope = triage.Envelope;

        var flag = new OrganisationSecurityFlag
        {
            EventId = Guid.CreateVersion7(),
            OrgKey = envelope.OwnerOrgKey,
            SubmissionId = envelope.SubmissionId,
            FileId = envelope.FileId,
            SanitisedFileName = envelope.SanitisedFileName,
            Extension = envelope.Extension,
            Verdict = triage.Verdict,
            DefenderCorrelationId = triage.DefenderCorrelationId,
            MalwareNamesFound = triage.MalwareNames is { Count: > 0 } ? triage.MalwareNames.ToArray() : null,
            QuarantineBlobName = triage.QuarantineBlobName,
            UploadedByActorId = envelope.UploadedByActorId,
            OccurredAtUtc = triage.OccurredAtUtc
        };

        var saveResult = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.RecordSecurityFlag,
            () => securityFlagStore.AppendFlagAsync(flag, cancellationToken),
            blobName => new ProcessStepDetails(
                ItemCount: 1,
                Summary: $"Recorded security flag for org '{envelope.OwnerOrgKey}' at '{blobName}'."),
            err => new ProcessStepDetails(
                SubmissionProcessOutcome.Failed,
                ItemCount: 1,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            runtimeAddress: stepContext.RuntimeAddress);

        if (saveResult.IsFailure)
        {
            return new WorkflowStepOutcome(
                Succeeded: false,
                HaltPipeline: false,
                Summary: $"Failed to record organisation security flag: {saveResult.Error.Description ?? saveResult.Error.Code}",
                ItemsEvaluated: 1,
                ViolationCount: 1);
        }

        triage.SecurityFlagRecorded = true;

        return new WorkflowStepOutcome(
            Succeeded: true,
            Summary: $"Recorded security flag for org '{envelope.OwnerOrgKey}'.",
            ItemsEvaluated: 1);
    }
}
