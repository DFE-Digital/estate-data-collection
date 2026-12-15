using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Common.Helpers;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Steps;

public sealed class QualityRulesWorkflowStep(
    IBusinessLogicValidator logicValidator
) : WorkflowStepBase
{
    public const string Address = "quality-rules";

    public override string StepName => Address;

    public override bool DefaultEnabled => true;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.GroupGoverned;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.QualityRulesValidator;

    public override WorkflowEngineDescriptor EngineDescriptor =>
        new(
            Address,
            WorkflowMessages.QualityRulesCoordinatorDisplayName,
            ValidationEngineKinds.QualityRule,
            WorkflowMessages.QualityRulesCoordinatorDescription);

    public override StepRunDecision CanRun(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext)
    {
        var baseDecision = base.CanRun(context, stepContext);
        if (!baseDecision.Allowed)
        {
            return baseDecision;
        }

        if (context.Schema.Rules is not { Count: > 0 })
        {
            return StepRunDecision.Disabled(WorkflowMessages.NoQualityRulesConfigured);
        }

        if (context.IsDraftUpdate && !context.Options.RunQualityRulesOnDraftUpdate)
        {
            return StepRunDecision.Skip(WorkflowMessages.SkippedDuringDraftUpdateDetailed);
        }

        return StepRunDecision.Allow();
    }

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var rules = context.Schema.Rules!;
        var distinctEngines = rules
            .Select(r => r.ResolveEngine(context.Options.DefaultEngine))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var engineList = string.Join(", ", distinctEngines);

        var logicResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            () => context.AmbientContext.Count > 0 || context.Policy.NumericToleranceOverride.HasValue
                ? logicValidator.ValidateAsync(
                    context.RawPayloadJson,
                    rules,
                    context.AmbientContext.Count > 0 ? context.AmbientContext : null,
                    context.EffectiveNumericTolerance,
                    cancellationToken)
                : logicValidator.ValidateAsync(
                    context.RawPayloadJson,
                    rules,
                    cancellationToken),
            val =>
            {
                var blockingRuleIssues = ValidationIssuesHelper.GetBlockingIssues(val.Errors, context.Policy.FailOnMinimumSeverity);
                var totalIssueCount = val.Errors?.Count ?? 0;
                return new ProcessStepDetails(
                    Outcome: blockingRuleIssues.Count == 0
                        ? SubmissionProcessOutcome.Succeeded
                        : SubmissionProcessOutcome.ValidationErrorsFound,
                    ItemCount: rules.Count,
                    Summary: totalIssueCount == 0
                        ? WorkflowMessages.EvaluatedQualityRulesZeroFailures(rules.Count)
                        : blockingRuleIssues.Count == 0
                            ? WorkflowMessages.EvaluatedQualityRulesAdvisory(rules.Count, totalIssueCount)
                            : WorkflowMessages.EvaluatedQualityRulesBlocking(rules.Count, blockingRuleIssues.Count),
                    Errors: MapAuditIssues(val.Errors));
            },
            err => new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Failed,
                ItemCount: rules.Count,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            engineOverride: engineList,
            runtimeAddress: stepContext.RuntimeAddress);

        if (logicResult.IsFailure)
        {
            return logicResult.Error;
        }

        if (logicResult.Value.EngineTraces is { Count: > 0 } ruleTraces)
        {
            foreach (var trace in ruleTraces)
            {
                context.EngineTraces.Add(string.IsNullOrWhiteSpace(trace.RuntimeAddress)
                    ? trace with { RuntimeAddress = stepContext.RuntimeAddress }
                    : trace);
            }
        }

        if (logicResult.Value.Errors is { Count: > 0 } logicErrors)
        {
            context.AllIssues.AddRange(logicErrors);
        }

        var hasBlocking = ValidationIssuesHelper.HasIssuesAtOrAbove(
            logicResult.Value.Errors ?? [],
            context.Policy.FailOnMinimumSeverity);

        return new WorkflowStepOutcome(Succeeded: !hasBlocking, SuppressRunnerTrace: true);
    }

    public override void RecordSkipped(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        string reason)
    {
        if (context.Schema.Rules is not { Count: > 0 } rules)
        {
            return;
        }

        var distinctEngines = rules
            .Select(r => r.ResolveEngine(context.Options.DefaultEngine))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var engineList = string.Join(", ", distinctEngines);
        RecordSkippedInternal(context, stepContext, rules, distinctEngines, engineList, reason);
    }

    private void RecordSkippedInternal(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        IReadOnlyList<BusinessRule> rules,
        string[] distinctEngines,
        string engineList,
        string summary)
    {
        ExecutionScope.Current?.RecordSkipped(
            ProcessDescriptor,
            itemCount: rules.Count,
            summary: summary,
            engineOverride: engineList,
            runtimeAddress: stepContext.RuntimeAddress);

        foreach (var engineId in distinctEngines)
        {
            var countForEngine = rules.Count(r =>
                string.Equals(r.ResolveEngine(context.Options.DefaultEngine), engineId, StringComparison.OrdinalIgnoreCase));

            context.EngineTraces.Add(new ValidationEngineTrace(
                Descriptor: ResolveRuleEngineDescriptor(engineId),
                Outcome: SubmissionProcessOutcome.Skipped,
                ItemsEvaluated: countForEngine,
                ViolationCount: 0,
                DurationMs: 0,
                Summary: summary,
                RuntimeAddress: stepContext.RuntimeAddress));
        }
    }

    private WorkflowEngineDescriptor ResolveRuleEngineDescriptor(string engineId)
    {
        var registered = logicValidator.GetRegisteredEngines();
        if (registered is not null)
        {
            foreach (var descriptor in registered)
            {
                if (string.Equals(descriptor.EngineId, engineId, StringComparison.OrdinalIgnoreCase))
                {
                    return descriptor;
                }
            }
        }

        return new WorkflowEngineDescriptor(
            EngineId: engineId,
            DisplayName: engineId,
            Kind: ValidationEngineKinds.QualityRule,
            Description: WorkflowMessages.QualityRuleEngineDescription(engineId));
    }

    private static IReadOnlyList<SubmissionAuditValidationIssue>? MapAuditIssues(IReadOnlyList<ValidationError>? validationErrors)
    {
        return validationErrors is { Count: > 0 }
            ? validationErrors
                .Select(e => new SubmissionAuditValidationIssue(e.PropertyPath, e.Message, e.RuleId, e.Severity))
                .ToArray()
            : null;
    }
}
