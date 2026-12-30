using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Workflow.ContextItems;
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
    IBusinessLogicValidator logicValidator,
    IContractDialectRegistry? dialectRegistry = null
) : WorkflowStepBase
{
    public const string Address = "quality-rules";

    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;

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

        var dialect = _dialectRegistry.ResolveResolvedSchema(context.Schema);
        var hasRules = context.Schema.Rules is { Count: > 0 };
        var hasDialectRules = (dialect.AsCapability<IDialectRuleEvaluator>()?.GetAdditionalRuleCount(context.Schema) ?? 0) > 0;
        var hasFileManifestBinding = context.Schema.Metadata.FilePolicy is { Enabled: true } fp &&
                                     (fp.ManifestBinding is not null || dialect.AsCapability<IDialectPolicyProvider>()?.GetDefaultFileManifestBinding(context.Schema) is not null);
        if (!hasRules && !hasDialectRules && !hasFileManifestBinding)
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
        var rules = context.Schema.Rules ?? [];
        var dialect = _dialectRegistry.ResolveResolvedSchema(context.Schema);
        var ruleEvaluator = dialect.AsCapability<IDialectRuleEvaluator>();
        var dialectEngines = ruleEvaluator?.GetAdditionalRuleEngines(context.Schema) ?? [];
        var dialectRuleCount = ruleEvaluator?.GetAdditionalRuleCount(context.Schema) ?? 0;
        var distinctEngines = rules
            .Select(r => r.ResolveEngine(context.Options.DefaultEngine))
            .Concat(dialectEngines)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var engineList = string.Join(", ", distinctEngines);
        var totalRuleCount = rules.Count + dialectRuleCount;

        var needsExtendedOptions = !dialect.IsNullDialect() ||
                                   context.Schema.Metadata.FilePolicy is { Enabled: true, ManifestBinding: not null };

        System.Text.Json.Nodes.JsonNode? preparsedNode = null;
        if (logicValidator is IPreparsedBusinessLogicValidator &&
            context.TryGetItem<PayloadContextItem>(out var payloadItem) &&
            payloadItem.TryGetOrParseNode(out var cachedNode, out _))
        {
            preparsedNode = cachedNode;
        }

        var logicResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            () => needsExtendedOptions || preparsedNode is not null
                ? logicValidator.ValidateAsync(
                    context.RawPayloadJson,
                    rules,
                    new BusinessRuleValidationOptions(
                        AdditionalAmbientContext: context.AmbientContext.Count > 0 ? context.AmbientContext : null,
                        NumericToleranceOverride: context.EffectiveNumericTolerance,
                        DialectAttachments: context.Schema.DialectAttachments,
                        ValidationPolicy: context.Policy,
                        OperationKind: context.OperationKind,
                        FilePolicy: context.Schema.Metadata.FilePolicy,
                        PreparsedRootNode: preparsedNode),
                    cancellationToken)
                : context.AmbientContext.Count > 0 || context.Policy.NumericToleranceOverride.HasValue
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
                    ItemCount: totalRuleCount,
                    Summary: totalIssueCount == 0
                        ? WorkflowMessages.EvaluatedQualityRulesZeroFailures(totalRuleCount)
                        : blockingRuleIssues.Count == 0
                            ? WorkflowMessages.EvaluatedQualityRulesAdvisory(totalRuleCount, totalIssueCount)
                            : WorkflowMessages.EvaluatedQualityRulesBlocking(totalRuleCount, blockingRuleIssues.Count),
                    Errors: MapAuditIssues(val.Errors));
            },
            err => new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Failed,
                ItemCount: totalRuleCount,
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
        var rules = context.Schema.Rules ?? [];
        var dialect = _dialectRegistry.ResolveResolvedSchema(context.Schema);
        var ruleEvaluator = dialect.AsCapability<IDialectRuleEvaluator>();
        var dialectEngines = ruleEvaluator?.GetAdditionalRuleEngines(context.Schema) ?? [];
        var dialectRuleCount = ruleEvaluator?.GetAdditionalRuleCount(context.Schema) ?? 0;
        var hasFileManifestBinding = context.Schema.Metadata.FilePolicy is { Enabled: true } fp &&
                                     (fp.ManifestBinding is not null || dialect.AsCapability<IDialectPolicyProvider>()?.GetDefaultFileManifestBinding(context.Schema) is not null);

        var totalItemCount = rules.Count + dialectRuleCount + (hasFileManifestBinding ? 1 : 0);
        if (totalItemCount == 0)
        {
            return;
        }

        var distinctEngines = rules
            .Select(r => r.ResolveEngine(context.Options.DefaultEngine))
            .Concat(dialectEngines)
            .Concat(hasFileManifestBinding ? ["file-manifest"] : [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var engineList = string.Join(", ", distinctEngines);
        RecordSkippedInternal(context, stepContext, rules, dialectRuleCount, hasFileManifestBinding, distinctEngines, engineList, reason);
    }

    private void RecordSkippedInternal(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        IReadOnlyList<BusinessRule> rules,
        int dialectRuleCount,
        bool hasFileManifestBinding,
        string[] distinctEngines,
        string engineList,
        string summary)
    {
        var totalItemCount = rules.Count + dialectRuleCount + (hasFileManifestBinding ? 1 : 0);
        ExecutionScope.Current?.RecordSkipped(
            ProcessDescriptor,
            itemCount: totalItemCount,
            summary: summary,
            engineOverride: engineList,
            runtimeAddress: stepContext.RuntimeAddress);

        foreach (var engineId in distinctEngines)
        {
            var countForEngine = rules.Count(r =>
                string.Equals(r.ResolveEngine(context.Options.DefaultEngine), engineId, StringComparison.OrdinalIgnoreCase));

            if (countForEngine == 0)
            {
                countForEngine = string.Equals(engineId, "file-manifest", StringComparison.OrdinalIgnoreCase)
                    ? (hasFileManifestBinding ? 1 : 0)
                    : dialectRuleCount;
            }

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
