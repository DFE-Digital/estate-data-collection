using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class ActiveListCodesFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "active", EdcEnvelopeFunctions.Category, 1, 1, ["listId"],
        "Returns the list of active value codes for a contract reference data list.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count == 0 || args[0] is not string listId)
        {
            return new List<object?>();
        }

        return idx.ActiveCodesByListId.TryGetValue(listId, out var codes)
            ? codes
            : new List<object?>();
    }
}