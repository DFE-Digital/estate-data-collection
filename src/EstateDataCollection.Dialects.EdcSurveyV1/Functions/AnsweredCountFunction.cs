using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class AnsweredCountFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "answeredCount", EdcEnvelopeFunctions.Category, 1, 1, ["questionId"],
        "Number of distinct entities in the submission that have answered questionId.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count == 0 || args[0] is not string questionId)
        {
            return 0L;
        }

        if (!idx.AnswersByQuestionId.TryGetValue(questionId, out var answers) || answers.Count == 0)
        {
            return 0L;
        }

        var distinctEntities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ans in answers)
        {
            if (ans.IsUnknown || EdcSubmissionIndex.IsNonBlank(ans.Value))
            {
                distinctEntities.Add(ans.EntityId);
            }
        }

        return (long)distinctEntities.Count;
    }
}