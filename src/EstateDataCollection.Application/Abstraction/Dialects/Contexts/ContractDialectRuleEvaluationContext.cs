using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Dialects.Contexts;

/// <summary>
/// Context handed to <see cref="Capabilities.IDialectRuleEvaluator.EvaluateAdditionalRules"/>
/// during runtime quality rule evaluation.
/// </summary>
public sealed class ContractDialectRuleEvaluationContext(
    JsonNode rootNode,
    RuleFunctionExecutionContext functionContext,
    BusinessRuleValidationOptions validationOptions,
    List<ValidationError> violations,
    Func<string, IQualityRuleEngine?> resolveEngine,
    Action<WorkflowEngineDescriptor, int, int, long, bool, string?> recordEngineMetrics,
    Action<string, string, string, string, string> recordRuleViolation,
    CancellationToken cancellationToken)
{
    public JsonNode RootNode { get; } = rootNode;

    public RuleFunctionExecutionContext FunctionContext { get; } = functionContext;

    public BusinessRuleValidationOptions ValidationOptions { get; } = validationOptions;

    public List<ValidationError> Violations { get; } = violations;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    public IQualityRuleEngine? ResolveEngine(string engineName) => resolveEngine(engineName);

    public void RecordEngineMetrics(
        WorkflowEngineDescriptor descriptor,
        int rulesEvaluated,
        int violationCount,
        long elapsedTicks,
        bool hasFailure,
        string? lastErrorSummary)
    {
        recordEngineMetrics(descriptor, rulesEvaluated, violationCount, elapsedTicks, hasFailure, lastErrorSummary);
    }

    public void RecordRuleViolation(
        string ruleId,
        string engineId,
        string severityKey,
        string propertyPath,
        string message)
    {
        recordRuleViolation(ruleId, engineId, severityKey, propertyPath, message);
    }
}
