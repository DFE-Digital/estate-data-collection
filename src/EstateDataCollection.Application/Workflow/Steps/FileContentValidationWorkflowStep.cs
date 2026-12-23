using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Steps;

/// <summary>
/// <see cref="WorkflowStepGovernanceTier.PlatformGoverned"/> clean-triage step delegating to
/// <see cref="IFileValidatorCoordinator"/> to run matching Scrutor-discovered <see cref="IFileValidator"/>
/// plugins (magic bytes, OOXML macros, PDF header, CSV encoding, CAD/GIS headers) (ADR 0032, ADR 0033).
/// </summary>
public sealed class FileContentValidationWorkflowStep(
    IFileValidatorCoordinator validatorCoordinator
) : WorkflowStepBase
{
    public const string Address = "file-content-validation";

    private static readonly IReadOnlySet<WorkflowOperationKind> SupportedOps =
        new HashSet<WorkflowOperationKind> { WorkflowOperationKind.FileTriage };

    public static WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Address,
        DisplayName: "File Content & Structure Validator",
        Kind: ValidationEngineKinds.FileTriage,
        Description: "Runs registered IFileValidator plugins (magic bytes, OOXML macro checks, PDF/CSV/CAD headers) against verified file streams.");

    public override string StepName => Address;

    public override bool DefaultEnabled => true;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.PlatformGoverned;

    public override IReadOnlySet<WorkflowOperationKind>? SupportedOperations => SupportedOps;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.FileContentValidation;

    public override WorkflowEngineDescriptor EngineDescriptor => Descriptor;

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var triage = context.GetRequiredItem<FileTriageContextItem>();
        var envelope = triage.Envelope;

        var input = new FileInspectionInput(
            FileId: envelope.FileId,
            SubmissionId: envelope.SubmissionId,
            SanitisedFileName: envelope.SanitisedFileName,
            Extension: envelope.Extension,
            DeclaredContentType: envelope.DeclaredContentType,
            ActualSizeBytes: triage.VerifiedSizeBytes ?? envelope.DeclaredSizeBytes,
            HeaderBytes: triage.HeaderBytes,
            MaxOfficeZipEntries: triage.FileOptions.MaxOfficeZipEntries,
            DetectedContentType: triage.DetectedContentType);

        var coordResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            () => validatorCoordinator.ValidateAsync(
                input,
                openSeekableStreamAsync: _ =>
                {
                    var view = triage.OpenSeekableContentView();
                    return Task.FromResult(view is not null
                        ? Result<Stream>.Success(view)
                        : Result<Stream>.Failure(Error.Failure(
                            ErrorCodes.StorageReadFailed,
                            new { Message = "Verified content stream is unavailable for seekable validation." })));
                },
                cancellationToken),
            res => new ProcessStepDetails(
                res.IsValid ? SubmissionProcessOutcome.Succeeded : SubmissionProcessOutcome.Failed,
                ItemCount: res.Traces.Count,
                Summary: res.IsValid
                    ? $"Passed {res.Traces.Count} content validator(s) ({res.DetectedContentType})."
                    : res.InternalDetail ?? res.PublicReason),
            err => new ProcessStepDetails(
                SubmissionProcessOutcome.Failed,
                ItemCount: 1,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            runtimeAddress: stepContext.RuntimeAddress);

        if (coordResult.IsFailure)
        {
            triage.IsTransientFailure = true;
            return new WorkflowStepOutcome(
                Succeeded: false,
                HaltPipeline: true,
                Summary: coordResult.Error.Description ?? coordResult.Error.Code,
                IsTransientFailure: true);
        }

        var outcome = coordResult.Value;
        foreach (var trace in outcome.Traces)
        {
            context.EngineTraces.Add(trace with { RuntimeAddress = stepContext.RuntimeAddress });
        }

        triage.DetectedContentType = outcome.DetectedContentType;

        if (!outcome.IsValid)
        {
            triage.RejectionCode = outcome.FailureCode ?? FilePublicFailureCode.FileRejectedInvalidType;
            triage.RejectionPublicReason = outcome.PublicReason ?? FileMessages.GenericInvalidFailureReason;
            triage.RejectionInternalDetail = outcome.InternalDetail ?? outcome.PublicReason;

            return new WorkflowStepOutcome(
                Succeeded: false,
                HaltPipeline: true,
                Summary: triage.RejectionInternalDetail,
                ItemsEvaluated: Math.Max(1, outcome.Traces.Count),
                ViolationCount: 1,
                SuppressRunnerTrace: outcome.Traces.Count > 0);
        }

        return new WorkflowStepOutcome(
            Succeeded: true,
            Summary: $"Validated content format '{outcome.DetectedContentType}' across {outcome.Traces.Count} validator(s).",
            ItemsEvaluated: Math.Max(1, outcome.Traces.Count),
            SuppressRunnerTrace: outcome.Traces.Count > 0);
    }
}
