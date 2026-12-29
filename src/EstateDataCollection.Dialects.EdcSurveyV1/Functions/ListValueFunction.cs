using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class ListValueFunction : IBuiltInRuleFunction
{
    private static readonly Dictionary<string, object?> MissingValueSentinel = new(StringComparer.Ordinal)
    {
        ["code"] = string.Empty,
        ["label"] = string.Empty,
        ["parentList"] = string.Empty,
        ["parentCode"] = string.Empty,
        ["active"] = false
    };

    public RuleFunctionDescriptor Descriptor { get; } = new(
        "listValue", EdcEnvelopeFunctions.Category, 2, 2, ["listId", "code"],
        "Returns the reference data value entry (with parentList/parentCode defaults hydrated).",
        EdcEnvelopeFunctions.CelOnlyEngines);

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count < 2 || args[0] is not string listId || args[1] is not string code)
        {
            return MissingValueSentinel;
        }

        return idx.ListValuesByListAndCode.TryGetValue((listId, code), out var val)
            ? val
            : MissingValueSentinel;
    }
}