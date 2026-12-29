using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class LevelFunction : IBuiltInRuleFunction
{
    private static readonly Dictionary<string, object?> MissingLevelSentinel = new(StringComparer.Ordinal)
    {
        ["code"] = string.Empty,
        ["parentLevels"] = new List<object?>(),
        ["typeLists"] = new List<object?>(),
        ["elementRequired"] = false,
        ["kind"] = "physical"
    };

    public RuleFunctionDescriptor Descriptor { get; } = new(
        "level", EdcEnvelopeFunctions.Category, 1, 1, ["levelCode"],
        "Returns the contract location level definition with safe defaults hydrated.",
        EdcEnvelopeFunctions.CelOnlyEngines);

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count == 0 || args[0] is not string levelCode)
        {
            return MissingLevelSentinel;
        }

        return idx.LevelsByCode.TryGetValue(levelCode, out var lvl)
            ? lvl
            : MissingLevelSentinel;
    }
}