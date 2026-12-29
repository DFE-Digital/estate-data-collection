using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Functions.BuiltIn;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class RefsFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "refs", EdcEnvelopeFunctions.Category, 1, 1, ["questionId"],
        "Flattens all codes/references given in answers(questionId) on the current entity into one list.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count == 0 || args[0] is not string questionId)
        {
            return new List<object?>();
        }

        var directAnswers = idx.GetDirectAnswers(context?.CurrentEntityId, questionId);
        var result = new List<object?>();
        foreach (var ans in directAnswers)
        {
            foreach (var code in StdCoreFunctions.CoerceToCodesList(ans))
            {
                result.Add(code);
            }
        }

        return result;
    }
}