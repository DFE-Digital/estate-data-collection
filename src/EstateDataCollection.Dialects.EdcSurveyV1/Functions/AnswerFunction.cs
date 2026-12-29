using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class AnswerFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "answer", EdcEnvelopeFunctions.Category, 1, 1, ["questionId"],
        "Returns the answer to questionId on the current entity, falling back to nearest ancestor (null if unanswered).");

    public object? Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count == 0 || args[0] is not string questionId)
        {
            return null;
        }

        return idx.GetAnswerWithAncestorFallback(context?.CurrentEntityId, questionId);
    }
}