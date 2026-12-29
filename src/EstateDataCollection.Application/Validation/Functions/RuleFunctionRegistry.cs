using System.Collections.Frozen;
using EstateDataCollection.Application.Validation.Functions.BuiltIn;

namespace EstateDataCollection.Application.Validation.Functions;

/// <summary>
/// Default singleton <see cref="IRuleFunctionRegistry"/> aggregating all <see cref="IRuleFunctionProvider"/>
/// and <see cref="IRuleFunctionContextInitializer"/> registrations (generic <c>std-core</c> + any plugin providers).
/// </summary>
public sealed class RuleFunctionRegistry : IRuleFunctionRegistry
{
    private static readonly Lazy<RuleFunctionRegistry> BuiltInDefault = new(CreateBuiltInDefault);

    /// <summary>
    /// Fallback registry populated with generic <c>std-core</c> functions for standalone construction
    /// in unit tests that do not spin up a full DI container.
    /// </summary>
    public static IRuleFunctionRegistry Default => BuiltInDefault.Value;

    private readonly IReadOnlyList<IBuiltInRuleFunction> _allFunctions;
    private readonly FrozenDictionary<string, IBuiltInRuleFunction> _functionsByName;
    private readonly IReadOnlyList<RuleFunctionDescriptor> _catalog;
    private readonly IReadOnlyList<IRuleFunctionContextInitializer> _initializers;

    public RuleFunctionRegistry(
        IEnumerable<IRuleFunctionProvider> providers,
        IEnumerable<IRuleFunctionContextInitializer>? initializers = null)
    {
        ArgumentNullException.ThrowIfNull(providers);

        var byName = new Dictionary<string, IBuiltInRuleFunction>(StringComparer.Ordinal);
        var ordered = new List<IBuiltInRuleFunction>();

        foreach (var provider in providers)
        {
            foreach (var fn in provider.GetFunctions())
            {
                if (string.IsNullOrWhiteSpace(fn.Descriptor.Name))
                {
                    continue;
                }

                if (byName.TryAdd(fn.Descriptor.Name, fn))
                {
                    ordered.Add(fn);
                }
            }
        }

        _allFunctions = ordered.ToArray();
        _functionsByName = byName.ToFrozenDictionary(StringComparer.Ordinal);
        _catalog = ordered.Select(f => f.Descriptor).ToArray();
        _initializers = initializers?.ToArray() ?? [];
    }

    public IReadOnlyList<IBuiltInRuleFunction> GetFunctionsForEngine(string engineName)
    {
        if (string.IsNullOrWhiteSpace(engineName))
        {
            return [];
        }

        return _allFunctions
            .Where(f => f.Descriptor.SupportsEngine(engineName))
            .ToArray();
    }

    public bool TryGetFunction(string engineName, string functionName, out IBuiltInRuleFunction? function)
    {
        if (!string.IsNullOrWhiteSpace(functionName) &&
            _functionsByName.TryGetValue(functionName, out var candidate) &&
            candidate.Descriptor.SupportsEngine(engineName))
        {
            function = candidate;
            return true;
        }

        function = null;
        return false;
    }

    public IReadOnlyList<RuleFunctionDescriptor> GetCatalog() => _catalog;

    public IReadOnlyList<IRuleFunctionContextInitializer> GetContextInitializers() => _initializers;

    private static RuleFunctionRegistry CreateBuiltInDefault()
    {
        var provider = new BuiltInRuleFunctionProvider(StdCoreFunctions.CreateAll());
        return new RuleFunctionRegistry([provider], []);
    }
}
