using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Steps;

public sealed class IdentifierExtractionWorkflowStep(
    IContractDialectRegistry? dialectRegistry = null
) : WorkflowStepBase
{
    public const string Address = "identifier-extraction";

    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;

    public override string StepName => Address;

    public override bool DefaultEnabled => true;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.GroupGoverned;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.IdentifierExtractor;

    public override WorkflowEngineDescriptor EngineDescriptor => PayloadIdentifierExtractor.Descriptor;

    public override StepRunDecision CanRun(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext)
    {
        var baseDecision = base.CanRun(context, stepContext);
        if (!baseDecision.Allowed)
        {
            return baseDecision;
        }

        if (context.IsDraftUpdate && !context.Options.ValidateIdentifierOnDraftUpdate)
        {
            return StepRunDecision.Skip(WorkflowMessages.SkippedDuringDraftUpdateDetailed);
        }

        return StepRunDecision.Allow();
    }

    public override Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var identifierEval = ExecutionScope.StepSync(
            ProcessDescriptor,
            () => PayloadIdentifierExtractor.Evaluate(context.RawPayloadJson, context.Schema, context.Options, _dialectRegistry),
            eval =>
            {
                if (!eval.IsEnabled)
                {
                    return new ProcessStepDetails(
                        Outcome: SubmissionProcessOutcome.Skipped,
                        Summary: WorkflowMessages.IdentifierDisabledBySchema);
                }

                if (!eval.IsValid && eval.ValidationError is not null)
                {
                    return new ProcessStepDetails(
                        Outcome: SubmissionProcessOutcome.ValidationErrorsFound,
                        Summary: eval.ValidationError.Message,
                        ErrorCode: eval.FailureError?.Code,
                        Errors:
                        [
                            new SubmissionAuditValidationIssue(
                                eval.ValidationError.PropertyPath,
                                eval.ValidationError.Message,
                                eval.ValidationError.RuleId ?? eval.FailureError?.Code,
                                eval.ValidationError.Severity)
                        ]);
                }

                var idLabel = eval.Identifier is { } id
                    ? $"{id.Type}={id.Value}"
                    : WorkflowMessages.IdentifierNotRequiredBySchema;

                return new ProcessStepDetails(
                    Outcome: SubmissionProcessOutcome.Succeeded,
                    Summary: idLabel);
            },
            runtimeAddress: stepContext.RuntimeAddress);

        context.IdentifierEvaluation = identifierEval;

        if (!identifierEval.IsValid && identifierEval.ValidationError is not null)
        {
            var normalizedIdentifierPath = PayloadIdentifierExtractor.NormalisePathForComparison(identifierEval.ValidationError.PropertyPath);
            var alreadyReportedOnSamePath = context.AllIssues.Any(e =>
                e.Severity.IsAtOrAbove(context.Policy.FailOnMinimumSeverity) &&
                string.Equals(PayloadIdentifierExtractor.NormalisePathForComparison(e.PropertyPath), normalizedIdentifierPath, StringComparison.OrdinalIgnoreCase));

            if (!alreadyReportedOnSamePath)
            {
                var idError = string.IsNullOrWhiteSpace(identifierEval.ValidationError.EngineId)
                    ? identifierEval.ValidationError with { EngineId = Address }
                    : identifierEval.ValidationError;
                context.AllIssues.Add(idError);
            }
        }

        if (!identifierEval.IsEnabled)
        {
            return Task.FromResult(Result<WorkflowStepOutcome>.Success(
                new WorkflowStepOutcome(
                    Succeeded: identifierEval.IsValid,
                    Summary: WorkflowMessages.IdentifierDisabledBySchema,
                    WasSkipped: true,
                    TraceOutcome: SubmissionProcessOutcome.Skipped,
                    ItemsEvaluated: 0,
                    ViolationCount: 0,
                    TraceSummary: WorkflowMessages.IdentifierDisabledBySchema)));
        }

        var idSummary = !identifierEval.IsValid && identifierEval.ValidationError is not null
            ? identifierEval.ValidationError.Message
            : identifierEval.Identifier is { } extractedId
                ? $"{extractedId.Type}={extractedId.Value}"
                : WorkflowMessages.IdentifierNotRequiredBySchema;

        return Task.FromResult(Result<WorkflowStepOutcome>.Success(
            new WorkflowStepOutcome(
                Succeeded: identifierEval.IsValid,
                Summary: idSummary,
                TraceOutcome: identifierEval.IsValid
                    ? SubmissionProcessOutcome.Succeeded
                    : SubmissionProcessOutcome.ValidationErrorsFound,
                ItemsEvaluated: 1,
                ViolationCount: identifierEval.IsValid ? 0 : 1,
                TraceSummary: idSummary)));
    }
}
