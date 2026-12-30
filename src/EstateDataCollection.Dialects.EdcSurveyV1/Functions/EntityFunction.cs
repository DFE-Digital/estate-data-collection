using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class EntityFunction : IBuiltInRuleFunction
{
    private static readonly Dictionary<string, object?> MissingEntitySentinel = new(StringComparer.Ordinal)
    {
        ["entityId"] = string.Empty,
        ["levelCode"] = string.Empty,
        ["businessKey"] = string.Empty
    };

    public RuleFunctionDescriptor Descriptor { get; } = new(
        "entity", EdcEnvelopeFunctions.Category, 1, 1, ["entityId"],
        "Returns the submission entity with the given entityId.",
        EdcEnvelopeFunctions.CelOnlyEngines);

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count == 0 || args[0] is not string entityId)
        {
            return MissingEntitySentinel;
        }

        return idx.EntitiesById.TryGetValue(entityId, out var entity)
            ? entity.ClrMap
            : MissingEntitySentinel;
    }
}