using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class CountEvidenceFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "countEvidence", EdcEnvelopeFunctions.Category, 2, 2, ["questionId", "evidenceTag"],
        "Counts evidence files with evidenceTag linked to the question's answer or current entity.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count < 2 || args[0] is not string questionId || args[1] is not string tag)
        {
            return 0L;
        }

        var currentEntityId = context?.CurrentEntityId;
        var matchedAnswerIds = new HashSet<string>(StringComparer.Ordinal);
        var matchedEvidenceIds = new HashSet<string>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(currentEntityId) &&
            idx.AnswersByEntityAndQuestion.TryGetValue((currentEntityId, questionId), out var entityAnswers))
        {
            foreach (var ans in entityAnswers)
            {
                if (!string.IsNullOrWhiteSpace(ans.AnswerId))
                {
                    matchedAnswerIds.Add(ans.AnswerId);
                }

                foreach (var evId in ans.ValueEvidenceIds)
                {
                    if (idx.EvidenceById.TryGetValue(evId, out var ev) &&
                        string.Equals(ev.EvidenceTag, tag, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedEvidenceIds.Add(evId);
                    }
                }
            }
        }

        foreach (var ev in idx.EvidenceById.Values)
        {
            if (!string.Equals(ev.EvidenceTag, tag, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var (targetType, targetId, linkQId) in ev.Links)
            {
                if (string.Equals(targetType, "answer", StringComparison.OrdinalIgnoreCase) &&
                    matchedAnswerIds.Contains(targetId))
                {
                    matchedEvidenceIds.Add(ev.EvidenceId);
                    break;
                }

                if (string.Equals(targetType, "entity", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(targetId, currentEntityId, StringComparison.Ordinal) &&
                    (string.IsNullOrWhiteSpace(linkQId) || string.Equals(linkQId, questionId, StringComparison.Ordinal)))
                {
                    matchedEvidenceIds.Add(ev.EvidenceId);
                    break;
                }
            }
        }

        return (long)matchedEvidenceIds.Count;
    }
}