using System.Collections;
using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class UniqueAcrossFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "uniqueAcross", EdcEnvelopeFunctions.Category, 1, 1, ["questionSpec"],
        "True if every non-blank value across the comma-separated questions (or Q-n.part composite parts) is unique submission-wide.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count == 0 || args[0] is not string spec || string.IsNullOrWhiteSpace(spec))
        {
            return true;
        }

        // Memoize per submission: uniqueAcross(spec) is submission-global (independent of current entity),
        // reducing O(E * A) scans to O(A) once per distinct questionSpec.
        if (idx.TryGetCachedUniqueAcross(spec, out var cachedResult))
        {
            return cachedResult;
        }

        var isUnique = ComputeIsUnique(idx, spec);
        idx.CacheUniqueAcross(spec, isUnique);
        return isUnique;
    }

    private static bool ComputeIsUnique(EdcSubmissionIndex idx, string spec)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawToken in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dotIdx = rawToken.IndexOf('.');
            var questionId = dotIdx > 0 ? rawToken[..dotIdx].Trim() : rawToken;
            var partName = dotIdx > 0 ? rawToken[(dotIdx + 1)..].Trim() : null;

            if (!idx.AnswersByQuestionId.TryGetValue(questionId, out var answers))
            {
                continue;
            }

            foreach (var ans in answers)
            {
                var targetVal = ans.Value;
                if (!string.IsNullOrWhiteSpace(partName))
                {
                    targetVal = targetVal is IDictionary<string, object?> map && map.TryGetValue(partName, out var pv)
                        ? pv
                        : null;
                }

                if (!EdcSubmissionIndex.IsNonBlank(targetVal))
                {
                    continue;
                }

                if (targetVal is IEnumerable seq and not string and not IDictionary)
                {
                    foreach (var item in seq)
                    {
                        if (EdcSubmissionIndex.IsNonBlank(item) && !seen.Add(item!.ToString()!.Trim()))
                        {
                            return false;
                        }
                    }
                }
                else if (!seen.Add(targetVal!.ToString()!.Trim()))
                {
                    return false;
                }
            }
        }

        return true;
    }
}