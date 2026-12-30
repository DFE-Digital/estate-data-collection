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
        HashSet<string>? matchedEvidenceIds = null;

        if (!string.IsNullOrWhiteSpace(currentEntityId) &&
            idx.AnswersByEntityAndQuestion.TryGetValue((currentEntityId, questionId), out var entityAnswers))
        {
            foreach (var ans in entityAnswers)
            {
                foreach (var evId in ans.ValueEvidenceIds)
                {
                    if (idx.EvidenceById.TryGetValue(evId, out var ev) &&
                        string.Equals(ev.EvidenceTag, tag, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedEvidenceIds ??= new HashSet<string>(StringComparer.Ordinal);
                        matchedEvidenceIds.Add(evId);
                    }
                }

                if (!string.IsNullOrWhiteSpace(ans.AnswerId) &&
                    idx.EvidenceByAnswerId.TryGetValue(ans.AnswerId, out var answerLinkedEvidence))
                {
                    foreach (var ev in answerLinkedEvidence)
                    {
                        if (string.Equals(ev.EvidenceTag, tag, StringComparison.OrdinalIgnoreCase))
                        {
                            matchedEvidenceIds ??= new HashSet<string>(StringComparer.Ordinal);
                            matchedEvidenceIds.Add(ev.EvidenceId);
                        }
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(currentEntityId) &&
            idx.EvidenceByEntityId.TryGetValue(currentEntityId, out var entityLinkedEvidence))
        {
            foreach (var (ev, linkQId) in entityLinkedEvidence)
            {
                if (string.Equals(ev.EvidenceTag, tag, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrWhiteSpace(linkQId) || string.Equals(linkQId, questionId, StringComparison.Ordinal)))
                {
                    matchedEvidenceIds ??= new HashSet<string>(StringComparer.Ordinal);
                    matchedEvidenceIds.Add(ev.EvidenceId);
                }
            }
        }

        return (long)(matchedEvidenceIds?.Count ?? 0);
    }
}