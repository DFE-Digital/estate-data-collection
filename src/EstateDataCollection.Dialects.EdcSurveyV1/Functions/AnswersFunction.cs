using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class AnswersFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "answers", EdcEnvelopeFunctions.Category, 1, 1, ["questionId"],
        "Returns all answer values for questionId on the current entity only (no ancestor fallback).");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count == 0 || args[0] is not string questionId)
        {
            return new List<object?>();
        }

        return idx.GetDirectAnswers(context?.CurrentEntityId, questionId);
    }
}