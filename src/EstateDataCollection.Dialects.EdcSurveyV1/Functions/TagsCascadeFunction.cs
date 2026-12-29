using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class TagsCascadeFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "tagsCascade", EdcEnvelopeFunctions.Category, 1, 1, ["tags"],
        "True when each entity tag value sits under the preceding tag's value (parentCode).",
        EdcEnvelopeFunctions.CelOnlyEngines);

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        if (args.Count == 0 || args[0] is not IList<object?> tags || tags.Count <= 1)
        {
            return true;
        }

        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null)
        {
            return true;
        }

        string? prevListId = null;
        string? prevCode = null;

        for (var i = 0; i < tags.Count; i++)
        {
            if (tags[i] is not IDictionary<string, object?> tagMap)
            {
                return false;
            }

            var listId = tagMap.TryGetValue("listId", out var lObj) ? lObj as string : null;
            var code = tagMap.TryGetValue("code", out var cObj) ? cObj as string : null;
            if (string.IsNullOrWhiteSpace(listId) || string.IsNullOrWhiteSpace(code))
            {
                return false;
            }

            if (i > 0 && idx.ListValuesByListAndCode.TryGetValue((listId, code), out var valEntry))
            {
                var parentCode = valEntry.TryGetValue("parentCode", out var pcObj) ? pcObj as string : null;
                var parentList = valEntry.TryGetValue("parentList", out var plObj) ? plObj as string : null;

                if (!string.IsNullOrWhiteSpace(parentCode) &&
                    !string.Equals(parentCode, prevCode, StringComparison.Ordinal))
                {
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(parentList) &&
                    !parentList.StartsWith('(') &&
                    !string.Equals(parentList, prevListId, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            prevListId = listId;
            prevCode = code;
        }

        return true;
    }
}