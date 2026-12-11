using System.Diagnostics;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Validators.Workflow.Steps;

public sealed class IdentifierExtractionWorkflowStep : WorkflowStepBase
{
    public const string Address = "identifier-extraction";

    public override string StepName => Address;

    public override bool DefaultEnabled => true;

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
        var idStart = Stopwatch.GetTimestamp();
        var identifierEval = SubmissionExecutionScope.StepSync(
            ProcessDescriptor,
            () => PayloadIdentifierExtractor.Evaluate(context.RawPayloadJson, context.Schema, context.Options),
            eval =>
            {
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
            });
        var idDurationMs = (long)Stopwatch.GetElapsedTime(idStart).TotalMilliseconds;

        context.IdentifierEvaluation = identifierEval;

        if (!identifierEval.IsEnabled)
        {
            context.EngineTraces.Add(new ValidationEngineTrace(
                Descriptor: EngineDescriptor,
                Outcome: SubmissionProcessOutcome.Skipped,
                ItemsEvaluated: 0,
                ViolationCount: 0,
                DurationMs: idDurationMs,
                Summary: WorkflowMessages.IdentifierDisabledBySchema,
                RuntimeAddress: stepContext.RuntimeAddress));
        }
        else
        {
            var idSummary = !identifierEval.IsValid && identifierEval.ValidationError is not null
                ? identifierEval.ValidationError.Message
                : identifierEval.Identifier is { } id
                    ? $"{id.Type}={id.Value}"
                    : WorkflowMessages.IdentifierNotRequiredBySchema;

            context.EngineTraces.Add(new ValidationEngineTrace(
                Descriptor: EngineDescriptor,
                Outcome: identifierEval.IsValid
                    ? SubmissionProcessOutcome.Succeeded
                    : SubmissionProcessOutcome.ValidationErrorsFound,
                ItemsEvaluated: 1,
                ViolationCount: identifierEval.IsValid ? 0 : 1,
                DurationMs: idDurationMs,
                Summary: idSummary,
                RuntimeAddress: stepContext.RuntimeAddress));
        }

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

        return Task.FromResult(Result<WorkflowStepOutcome>.Success(
            new WorkflowStepOutcome(Succeeded: identifierEval.IsValid)));
    }
}
