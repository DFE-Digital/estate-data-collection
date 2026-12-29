using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class AnswerAtFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "answerAt", EdcEnvelopeFunctions.Category, 2, 2, ["ref", "questionId"],
        "Returns the answer to questionId on the entity identified by ref (subtree-scoped for physical levels, submission-wide for record levels).");

    public object? Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count < 2 || args[0] is not string locRef || args[1] is not string questionId)
        {
            return null;
        }

        var target = idx.FindEntityByRefInScope(context?.CurrentEntityId, locRef);
        return target is not null ? idx.GetDirectAnswer(target.EntityId, questionId) : null;
    }
}