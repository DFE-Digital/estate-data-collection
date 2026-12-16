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
/// Platform-governed pre-flight step validating upload filename sanitisation, platform security
/// allowlist/always-denied extensions, MIME pairings, schema file policy opt-in, category rules,
/// and monotonic per-file size ceilings.
/// </summary>
public sealed class FilePolicyValidationWorkflowStep(
    IFileTypePolicyValidator policyValidator
) : WorkflowStepBase
{
    public const string Address = "file-policy-validation";

    private static readonly IReadOnlySet<WorkflowOperationKind> SupportedOps =
        new HashSet<WorkflowOperationKind> { WorkflowOperationKind.FileUploadPreflight };

    public static WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Address,
        DisplayName: "File Policy Validator",
        Kind: ValidationEngineKinds.FilePolicy,
        Description: "Validates filename safety, extension/MIME allowlists, schema file policy opt-in, categories, and size ceilings.");

    public override string StepName => Address;

    public override bool DefaultEnabled => true;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.PlatformGoverned;

    public override IReadOnlySet<WorkflowOperationKind>? SupportedOperations => SupportedOps;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.FilePolicyValidation;

    public override WorkflowEngineDescriptor EngineDescriptor => Descriptor;

    public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var preflight = context.GetRequiredItem<FileUploadPreflightContextItem>();
        var schemaItem = context.GetRequiredItem<SchemaContextItem>();

        var result = ExecutionScope.StepResultSync(
            ProcessDescriptor,
            () => policyValidator.ValidateUploadRequest(
                preflight.FileName,
                preflight.ContentType,
                preflight.SizeBytes,
                preflight.Category,
                preflight.ClientMetadata,
                schemaItem.Schema.Metadata),
            validated => new ProcessStepDetails(
                ItemCount: 1,
                Summary: $"Validated '{validated.SanitisedFileName}' ({validated.DeclaredContentType}, {validated.DeclaredSizeBytes} bytes)."),
            err => new ProcessStepDetails(
                SubmissionProcessOutcome.Failed,
                ItemCount: 1,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            runtimeAddress: stepContext.RuntimeAddress);

        if (result.IsFailure)
        {
            return Task.FromResult(Result<WorkflowStepOutcome>.Failure(result.Error));
        }

        preflight.ValidatedInput = result.Value;

        return Task.FromResult(Result<WorkflowStepOutcome>.Success(new WorkflowStepOutcome(
            Succeeded: true,
            Summary: $"Validated file upload policy for '{result.Value.SanitisedFileName}'.",
            ItemsEvaluated: 1)));
    }
}
