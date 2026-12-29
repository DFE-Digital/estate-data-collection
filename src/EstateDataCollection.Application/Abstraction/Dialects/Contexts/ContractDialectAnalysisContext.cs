using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Dialects.Contexts;

/// <summary>
/// Context handed to <see cref="Capabilities.IDialectContractAnalyser.AnalyseContract"/>
/// during pre-promotion static consistency analysis.
/// </summary>
public sealed class ContractDialectAnalysisContext(
    ContractConsistencyAnalysisRequest request,
    IRuleFunctionRegistry functionRegistry,
    IReadOnlyDictionary<string, IQualityRuleEngine> enginesByName,
    Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding,
    Action<string, string, string> validateCelFunctionCalls)
{
    public ContractConsistencyAnalysisRequest Request { get; } = request;

    public IRuleFunctionRegistry FunctionRegistry { get; } = functionRegistry;

    public IReadOnlyDictionary<string, IQualityRuleEngine> EnginesByName { get; } = enginesByName;

    public void AddFinding(
        RuleSeverity severity,
        string propertyPath,
        string message,
        string? ruleId = null,
        IReadOnlyDictionary<string, object?>? metadata = null)
    {
        addFinding(severity, propertyPath, message, ruleId, metadata);
    }

    public void ValidateCelFunctionCalls(string expression, string ruleId, string propertyPath)
    {
        validateCelFunctionCalls(expression, ruleId, propertyPath);
    }
}
