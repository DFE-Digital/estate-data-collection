using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Functions.BuiltIn;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class ExclusiveSelectedFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "exclusiveSelected", EdcEnvelopeFunctions.Category, 1, 1, ["value"],
        "True if the answer includes an exclusive code (e.g. NONE, UNKNOWN, N_A).");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        if (args.Count == 0 || args[0] is null)
        {
            return false;
        }

        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        IReadOnlySet<string> exclusiveSet;
        if (idx is not null &&
            !string.IsNullOrWhiteSpace(context?.CurrentQuestionId) &&
            idx.AnswerListIdByQuestionId.TryGetValue(context.CurrentQuestionId, out var listId))
        {
            exclusiveSet = idx.ExclusiveCodesByListId.TryGetValue(listId, out var listExclusive)
                ? listExclusive
                : EdcSubmissionIndex.DefaultExclusiveCodes;
        }
        else
        {
            exclusiveSet = idx?.ExclusiveCodes ?? EdcSubmissionIndex.DefaultExclusiveCodes;
        }

        foreach (var item in StdCoreFunctions.CoerceToCodesList(args[0]))
        {
            if (item is string code && exclusiveSet.Contains(code))
            {
                return true;
            }
        }

        return false;
    }
}