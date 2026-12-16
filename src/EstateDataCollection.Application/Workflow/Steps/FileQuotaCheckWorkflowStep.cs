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
/// Platform-governed pre-flight step enforcing anti-flooding lifetime envelope caps, active file
/// count limits (including unexpired <see cref="SubmissionFileStatus.AwaitingUpload"/>), cumulative
/// submission byte limits, and per-category file count quotas.
/// </summary>
public sealed class FileQuotaCheckWorkflowStep : WorkflowStepBase
{
    public const string Address = "file-quota-check";

    private static readonly IReadOnlySet<WorkflowOperationKind> SupportedOps =
        new HashSet<WorkflowOperationKind> { WorkflowOperationKind.FileUploadPreflight };

    public static WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Address,
        DisplayName: "File Quota Checker",
        Kind: ValidationEngineKinds.FilePolicy,
        Description: "Enforces submission active file count, cumulative size, category count, and anti-flooding lifetime envelope caps.");

    public override string StepName => Address;

    public override bool DefaultEnabled => true;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.PlatformGoverned;

    public override IReadOnlySet<WorkflowOperationKind>? SupportedOperations => SupportedOps;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.FileQuotaCheck;

    public override WorkflowEngineDescriptor EngineDescriptor => Descriptor;

    public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var preflight = context.GetRequiredItem<FileUploadPreflightContextItem>();
        var validated = preflight.ValidatedInput
            ?? throw new InvalidOperationException("file-policy-validation must succeed before file-quota-check.");

        var result = ExecutionScope.StepResultSync(
            ProcessDescriptor,
            () => CheckQuotas(preflight, validated),
            summary => new ProcessStepDetails(
                ItemCount: preflight.ExistingEnvelopes.Count,
                Summary: summary),
            err => new ProcessStepDetails(
                SubmissionProcessOutcome.Failed,
                ItemCount: preflight.ExistingEnvelopes.Count,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            runtimeAddress: stepContext.RuntimeAddress);

        if (result.IsFailure)
        {
            return Task.FromResult(Result<WorkflowStepOutcome>.Failure(result.Error));
        }

        return Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(
            Succeeded: true,
            Summary: result.Value,
            ItemsEvaluated: preflight.ExistingEnvelopes.Count + 1)));
    }

    private static Result<string> CheckQuotas(
        FileUploadPreflightContextItem preflight,
        ValidatedFileUploadPolicyInput validated)
    {
        var envelopes = preflight.ExistingEnvelopes;
        var policy = validated.EffectivePolicy;
        var now = preflight.UtcNow;

        // 1. Hard anti-flooding cap across all permanent envelopes ever created on this Draft submission.
        if (envelopes.Count >= policy.MaxTotalEnvelopesPerSubmission)
        {
            return Error.Validation(
                ErrorCodes.FileQuotaExceeded,
                new
                {
                    Message = FileMessages.TotalEnvelopeCapExceeded(
                        envelopes.Count,
                        policy.MaxTotalEnvelopesPerSubmission)
                });
        }

        // 2. Active & in-flight envelopes (includes unexpired AwaitingUpload, Scanning, PostProcessing, Ready, Promoted).
        var activeEnvelopes = envelopes
            .Where(e => IsQuotaConsuming(e.GetEffectiveStatus(now)))
            .ToArray();

        if (activeEnvelopes.Length >= policy.MaxFilesPerSubmission)
        {
            return Error.Validation(
                ErrorCodes.FileQuotaExceeded,
                new
                {
                    Message = FileMessages.ActiveFileCountQuotaExceeded(
                        activeEnvelopes.Length,
                        policy.MaxFilesPerSubmission)
                });
        }

        // 3. Cumulative submission byte cap.
        long existingActiveBytes = 0;
        foreach (var active in activeEnvelopes)
        {
            existingActiveBytes += active.EffectiveSizeBytes;
        }

        var projectedTotalBytes = existingActiveBytes + validated.DeclaredSizeBytes;
        if (projectedTotalBytes > policy.MaxSubmissionTotalSizeBytes)
        {
            return Error.Validation(
                ErrorCodes.FileQuotaExceeded,
                new
                {
                    Message = FileMessages.CumulativeSubmissionSizeExceeded(
                        projectedTotalBytes,
                        policy.MaxSubmissionTotalSizeBytes)
                });
        }

        // 4. Optional per-category active file cap.
        if (validated.MatchedCategory?.MaxFiles is > 0)
        {
            var activeInCategory = activeEnvelopes.Count(e =>
                string.Equals(e.Category, validated.MatchedCategory.Name, StringComparison.OrdinalIgnoreCase));

            if (activeInCategory >= validated.MatchedCategory.MaxFiles.Value)
            {
                return Error.Validation(
                    ErrorCodes.FileQuotaExceeded,
                    new
                    {
                        Message = FileMessages.CategoryFileCountExceeded(
                            validated.MatchedCategory.Name,
                            activeInCategory,
                            validated.MatchedCategory.MaxFiles.Value)
                    });
            }
        }

        return $"Quota checks passed ({activeEnvelopes.Length + 1}/{policy.MaxFilesPerSubmission} active files, {projectedTotalBytes:N0}/{policy.MaxSubmissionTotalSizeBytes:N0} bytes).";
    }

    private static bool IsQuotaConsuming(SubmissionFileStatus status) => status is
        SubmissionFileStatus.AwaitingUpload or
        SubmissionFileStatus.Scanning or
        SubmissionFileStatus.PostProcessing or
        SubmissionFileStatus.Ready or
        SubmissionFileStatus.Promoted;
}
