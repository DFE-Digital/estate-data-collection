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
/// <see cref="WorkflowStepGovernanceTier.SecurityInvariant"/> step that unconditionally deletes the
/// ephemeral binary from the Landing container so unsafe, unscanned, or post-triage bytes never linger
/// (ADR 0023, ADR 0032, ADR 0033).
/// </summary>
public sealed class FileLandingCleanupWorkflowStep(
    ILandingBlobStore landingBlobStore
) : WorkflowStepBase
{
    public const string Address = "file-landing-cleanup";

    private static readonly IReadOnlySet<WorkflowOperationKind> SupportedOps =
        new HashSet<WorkflowOperationKind> { WorkflowOperationKind.FileTriage };

    public static WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Address,
        DisplayName: "File Landing Blob Cleanup",
        Kind: ValidationEngineKinds.FileTriage,
        Description: "Unconditionally deletes untrusted or post-triage binaries from the Landing Storage container.");

    public override string StepName => Address;

    public override bool DefaultEnabled => true;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.SecurityInvariant;

    public override IReadOnlySet<WorkflowOperationKind>? SupportedOperations => SupportedOps;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.FileLandingCleanup;

    public override WorkflowEngineDescriptor EngineDescriptor => Descriptor;

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var triage = context.GetRequiredItem<FileTriageContextItem>();
        var envelope = triage.Envelope;
        var landingBlobName = envelope.LandingBlobName
                              ?? landingBlobStore.BuildLandingBlobName(envelope.SubmissionId, envelope.FileId);

        var deleteResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            () => landingBlobStore.DeleteLandingBlobAsync(landingBlobName, cancellationToken),
            existed => new ProcessStepDetails(
                ItemCount: existed ? 1 : 0,
                Summary: existed
                    ? $"Deleted landing blob '{landingBlobName}'."
                    : $"Landing blob '{landingBlobName}' already absent."),
            err => new ProcessStepDetails(
                SubmissionProcessOutcome.Failed,
                ItemCount: 1,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            runtimeAddress: stepContext.RuntimeAddress);

        if (deleteResult.IsFailure)
        {
            triage.IsTransientFailure = true;
            return new WorkflowStepOutcome(
                Succeeded: false,
                HaltPipeline: false,
                Summary: $"Failed to delete landing blob '{landingBlobName}': {deleteResult.Error.Description ?? deleteResult.Error.Code}",
                ItemsEvaluated: 1,
                ViolationCount: 1,
                IsTransientFailure: true);
        }

        triage.LandingDeleted = true;

        return new WorkflowStepOutcome(
            Succeeded: true,
            Summary: deleteResult.Value
                ? $"Deleted landing blob '{landingBlobName}'."
                : $"Landing blob '{landingBlobName}' was already deleted.",
            ItemsEvaluated: 1);
    }
}
