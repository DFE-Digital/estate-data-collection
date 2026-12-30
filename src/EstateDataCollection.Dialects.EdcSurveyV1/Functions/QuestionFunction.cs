using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class QuestionFunction : IBuiltInRuleFunction
{
    private static readonly Dictionary<string, object?> MissingQuestionSentinel = new(StringComparer.Ordinal)
    {
        ["id"] = string.Empty,
        ["questionId"] = string.Empty,
        ["sectionId"] = string.Empty,
        ["answerType"] = string.Empty,
        ["valueField"] = string.Empty,
        ["answerListId"] = string.Empty,
        ["targetLevel"] = string.Empty,
        ["allowUnknown"] = false,
        ["allowMultiple"] = false
    };

    public RuleFunctionDescriptor Descriptor { get; } = new(
        "question", EdcEnvelopeFunctions.Category, 1, 1, ["placementId"],
        "Returns the contract question placement definition for placementId.",
        EdcEnvelopeFunctions.CelOnlyEngines);

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count == 0 || args[0] is not string placementId)
        {
            return MissingQuestionSentinel;
        }

        return idx.QuestionsByPlacementId.TryGetValue(placementId, out var q)
            ? q
            : MissingQuestionSentinel;
    }
}