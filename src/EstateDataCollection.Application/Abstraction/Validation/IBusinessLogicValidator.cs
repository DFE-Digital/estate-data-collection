using System.Text.Json.Nodes;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Validation;

public interface IBusinessLogicValidator : IInfrastructure
{
    IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredEngines()
    {
        return [];
    }

    Result<IReadOnlyList<ValidationMessage>> ValidateRulesSyntax(
        string rawRulesJson,
        out IReadOnlyList<BusinessRule>? parsedRules);

    Task<Result<BusinessRuleValidationResult>> ValidateAsync(
        string payloadJson,
        IReadOnlyList<BusinessRule> rules,
        CancellationToken cancellationToken = default);

    Task<Result<BusinessRuleValidationResult>> ValidateAsync(
        string payloadJson,
        IReadOnlyList<BusinessRule> rules,
        IReadOnlyDictionary<string, JsonNode?>? additionalAmbientContext,
        double? numericToleranceOverride = null,
        CancellationToken cancellationToken = default)
    {
        return ValidateAsync(payloadJson, rules, cancellationToken);
    }

    Task<Result<BusinessRuleValidationResult>> ValidateAsync(
        string payloadJson,
        IReadOnlyList<BusinessRule> rules,
        BusinessRuleValidationOptions options,
        CancellationToken cancellationToken = default)
    {
        return ValidateAsync(
            payloadJson,
            rules,
            options.AdditionalAmbientContext,
            options.NumericToleranceOverride,
            cancellationToken);
    }
}

/// <summary>
/// Optional marker interface implemented by rule coordinators that natively support
/// <see cref="BusinessRuleValidationOptions.PreparsedRootNode"/> without reparsing the raw payload string.
/// </summary>
public interface IPreparsedBusinessLogicValidator : IBusinessLogicValidator;
