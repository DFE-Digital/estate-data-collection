using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class RecordRefFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "recordRef", EdcEnvelopeFunctions.Category, 0, 0, [],
        "Returns the current entity's reference.code (e.g. EFA1, EFAA), or null if absent.");

    public object? Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || string.IsNullOrWhiteSpace(context?.CurrentEntityId))
        {
            return null;
        }

        return idx.EntitiesById.TryGetValue(context.CurrentEntityId, out var entity)
            ? entity.ReferenceCode
            : null;
    }
}