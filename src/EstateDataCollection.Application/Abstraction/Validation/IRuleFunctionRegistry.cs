namespace EstateDataCollection.Application.Validation.Functions;

/// <summary>
/// Central registry exposing all available rule functions (by engine or full catalog)
/// and per-submission context initializers to quality rule engines and <c>ContractConsistencyAnalyser</c>.
/// </summary>
public interface IRuleFunctionRegistry
{
    IReadOnlyList<IBuiltInRuleFunction> GetFunctionsForEngine(string engineName);

    bool TryGetFunction(string engineName, string functionName, out IBuiltInRuleFunction? function);

    IReadOnlyList<RuleFunctionDescriptor> GetCatalog();

    IReadOnlyList<IRuleFunctionContextInitializer> GetContextInitializers();
}