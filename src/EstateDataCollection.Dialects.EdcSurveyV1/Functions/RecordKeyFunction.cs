using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class RecordKeyFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "recordKey", EdcEnvelopeFunctions.Category, 0, 0, [],
        "Returns the current entity's businessKey (e.g. URN or SI01).");

    public object? Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || string.IsNullOrWhiteSpace(context?.CurrentEntityId))
        {
            return null;
        }

        return idx.EntitiesById.TryGetValue(context.CurrentEntityId, out var entity)
            ? entity.BusinessKey
            : null;
    }
}