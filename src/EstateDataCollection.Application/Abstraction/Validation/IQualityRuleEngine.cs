using System.Text.Json.Nodes;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Validation;

public interface IQualityRuleEngine : IInfrastructure
{
    /// <summary>
    /// Case-insensitive engine identifier (e.g. "jsonlogic", "cel", "unique").
    /// </summary>
    string EngineName { get; }

    /// <summary>
    /// Declarative metadata describing this engine's identity.
    /// </summary>
    WorkflowEngineDescriptor Descriptor =>
        new(
            EngineName,
            EngineName,
            ValidationEngineKinds.QualityRule,
            $"Quality rule engine '{EngineName}'.");

    /// <summary>
    /// Validates the syntax/structure of the rule's implementation during schema verification.
    /// Returns an empty list if valid, or a list of syntax errors.
    /// </summary>
    IReadOnlyList<ValidationMessage> ValidateSyntax(BusinessRule rule, string ruleId);

    /// <summary>
    /// Evaluates the rule against a resolved context node (enriched with local + root properties).
    /// Returns true if the rule passes, false if violated, or a failure Result if evaluation faults.
    /// </summary>
    Result<bool> Evaluate(BusinessRule rule, JsonNode enrichedContextNode, JsonNode rootNode);
}