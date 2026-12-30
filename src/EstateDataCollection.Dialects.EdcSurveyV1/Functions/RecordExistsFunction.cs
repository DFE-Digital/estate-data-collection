using System.Text.Json.Nodes;
using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class RecordExistsFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "recordExists", EdcEnvelopeFunctions.Category, 1, 2, ["targetTypeOrId", "targetId"],
        "2-arg: checks target exists in submission; 1-arg: checks external register in ambient.reference/cde.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        if (args.Count == 2)
        {
            var idx = EdcEnvelopeFunctions.TryGetIndex(context);
            if (idx is null || args[0] is not string targetType || args[1] is not string targetId)
            {
                return false;
            }

            return targetType switch
            {
                "submission" => string.Equals(idx.SubmissionId, targetId, StringComparison.Ordinal),
                "entity" => idx.EntitiesById.ContainsKey(targetId),
                "answerSet" => idx.AnswerSetIds.Contains(targetId),
                "answer" => idx.AnswerIds.Contains(targetId),
                "evidence" => idx.EvidenceById.ContainsKey(targetId),
                _ => false
            };
        }

        if (args.Count == 1 && args[0] is string externalId && !string.IsNullOrWhiteSpace(externalId))
        {
            if (context?.AmbientContext is not { Count: > 0 })
            {
                return false;
            }

            return SearchAmbientForValue(context.AmbientContext, externalId);
        }

        return false;
    }

    private const int MaxSearchDepth = 16;

    private static bool SearchAmbientForValue(IReadOnlyDictionary<string, JsonNode?> ambient, string needle)
    {
        // Restrict 1-arg external register lookups strictly to ambient.reference and ambient.cde
        // (never scan cross_submission, files, or other ambient metadata).
        if (ambient.TryGetValue("ambient", out var nested) && nested is JsonObject ambientObj)
        {
            if (ContainsStringValue(ambientObj["reference"], needle, 0) ||
                ContainsStringValue(ambientObj["cde"], needle, 0))
            {
                return true;
            }
        }

        if (ambient.TryGetValue("reference", out var topRef) && ContainsStringValue(topRef, needle, 0))
        {
            return true;
        }

        if (ambient.TryGetValue("cde", out var topCde) && ContainsStringValue(topCde, needle, 0))
        {
            return true;
        }

        return false;
    }

    private static bool ContainsStringValue(JsonNode? node, string needle, int depth)
    {
        if (node is null || depth > MaxSearchDepth)
        {
            return false;
        }

        switch (node)
        {
            case JsonValue jv when jv.TryGetValue<string>(out var s):
                return string.Equals(s, needle, StringComparison.OrdinalIgnoreCase);
            case JsonArray arr:
                foreach (var item in arr)
                {
                    if (ContainsStringValue(item, needle, depth + 1))
                    {
                        return true;
                    }
                }

                return false;
            case JsonObject obj:
                foreach (var (_, v) in obj)
                {
                    if (ContainsStringValue(v, needle, depth + 1))
                    {
                        return true;
                    }
                }

                return false;
            default:
                return false;
        }
    }
}