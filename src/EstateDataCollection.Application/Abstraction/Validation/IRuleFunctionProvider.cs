namespace EstateDataCollection.Application.Validation.Functions;

/// <summary>
/// Supplies <see cref="IBuiltInRuleFunction"/> definitions to <see cref="IRuleFunctionRegistry"/>.
/// Built-in C# functions are supplied by <see cref="BuiltInRuleFunctionProvider"/>;
/// future custom/declarative function providers can implement this same interface.
/// </summary>
public interface IRuleFunctionProvider
{
    IReadOnlyList<IBuiltInRuleFunction> GetFunctions();
}