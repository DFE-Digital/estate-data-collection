namespace EstateDataCollection.Application.Validation.Functions;

/// <summary>
/// Collects all DI-discovered <see cref="IBuiltInRuleFunction"/> implementations into an immutable provider
/// (mirroring <c>BuiltInWorkflowDefinitionProvider</c>).
/// </summary>
public sealed class BuiltInRuleFunctionProvider(
    IEnumerable<IBuiltInRuleFunction> builtInFunctions) : IRuleFunctionProvider
{
    private readonly IReadOnlyList<IBuiltInRuleFunction> _functions =
        (builtInFunctions ?? throw new ArgumentNullException(nameof(builtInFunctions))).ToArray();

    public IReadOnlyList<IBuiltInRuleFunction> GetFunctions() => _functions;
}