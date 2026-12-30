using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class UnitFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "unit", EdcEnvelopeFunctions.Category, 1, 1, ["questionId"],
        "Returns the unit of measure sent with the answer to questionId on the current entity.");

    public object? Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count == 0 || args[0] is not string questionId || string.IsNullOrWhiteSpace(context?.CurrentEntityId))
        {
            return null;
        }

        if (idx.AnswersByEntityAndQuestion.TryGetValue((context.CurrentEntityId, questionId), out var list))
        {
            return list.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.Unit))?.Unit;
        }

        return null;
    }
}