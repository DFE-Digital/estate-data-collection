using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Workflow.Steps;

/// <summary>
/// Security-invariant terminal step on <c>file-upload-preflight</c> that suspends the pipeline awaiting
/// external direct-to-Landing upload and Microsoft Defender malware scan verdict, triggering persistence
/// of a durable <see cref="WorkflowSuspensionBookmark"/> via <see cref="Dispatch.PipelineDispatcher"/> (ADR 0031, ADR 0032).
/// </summary>
public sealed class FileAwaitExternalScanWorkflowStep(
    IOptions<FileManagementOptions> fileOptions
) : WorkflowStepBase
{
    public const string Address = "file-await-external-scan";
    public const string WaitingEventName = "FileScanVerdictReceived";
    public const string BookmarkEntityType = "SubmissionFile";

    private static readonly IReadOnlySet<WorkflowOperationKind> SupportedOps =
        new HashSet<WorkflowOperationKind> { WorkflowOperationKind.FileUploadPreflight };

    public static WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Address,
        DisplayName: "Await External Defender Scan",
        Kind: ValidationEngineKinds.FileIngestion,
        Description: "Suspends the file upload pre-flight workflow awaiting direct upload to Landing Storage and Microsoft Defender scan verdict.");

    public override string StepName => Address;

    public override bool DefaultEnabled => true;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.SecurityInvariant;

    public override IReadOnlySet<WorkflowOperationKind>? SupportedOperations => SupportedOps;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.FileAwaitExternalScan;

    public override WorkflowEngineDescriptor EngineDescriptor => Descriptor;

    public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var preflight = context.GetRequiredItem<FileUploadPreflightContextItem>();
        var opts = fileOptions.Value;

        var uploadExpiresAtUtc = preflight.UtcNow.AddMinutes(opts.SasExpiryMinutes);
        var bookmarkExpiresAtUtc = uploadExpiresAtUtc.AddMinutes(opts.ScanTimeoutMinutes);
        preflight.UploadExpiresAtUtc = uploadExpiresAtUtc;

        var entityRef = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["submissionId"] = preflight.SubmissionId.ToString(),
            ["fileId"] = preflight.FileId.ToString(),
            ["orgKey"] = preflight.OwnerOrgKey
        };

        if (!string.IsNullOrWhiteSpace(preflight.ValidatedInput?.SanitisedFileName))
        {
            entityRef["fileName"] = preflight.ValidatedInput.SanitisedFileName;
        }

        var reason = FileMessages.AwaitingUploadAndDefenderScan(preflight.FileId);

        return Task.FromResult(Result<WorkflowStepOutcome>.Success(
            WorkflowStepOutcome.Suspend(
                waitingForEvent: WaitingEventName,
                correlationKey: preflight.FileId.ToString(),
                resumeAtStepId: null,
                entityType: BookmarkEntityType,
                entityRef: entityRef,
                expiresAtUtc: bookmarkExpiresAtUtc,
                reason: reason,
                summary: reason)));
    }
}
