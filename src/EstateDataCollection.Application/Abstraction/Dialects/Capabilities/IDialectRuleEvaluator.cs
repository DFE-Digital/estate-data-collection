using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects.Contexts;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Abstraction.Dialects.Capabilities;

/// <summary>
/// Opt-in dialect capability contributing additional executable runtime validation rules
/// (beyond <c>schema.Rules</c>) and optional policy-gated severity downgrades.
/// </summary>
public interface IDialectRuleEvaluator
{
    bool HasAdditionalRules(BusinessRuleValidationOptions options) => false;

    int GetAdditionalRuleCount(ResolvedSchema schema) => 0;

    IReadOnlyList<string> GetAdditionalRuleEngines(ResolvedSchema schema) => [];

    bool TryDowngradeRuleViolation(
        BusinessRule rule,
        JsonNode contextNode,
        RuleFunctionExecutionContext functionContext,
        SchemaValidationPolicy? validationPolicy,
        out RuleSeverity downgradedSeverity)
    {
        downgradedSeverity = rule.Severity;
        return false;
    }

    void EvaluateAdditionalRules(ContractDialectRuleEvaluationContext context)
    {
    }
}
