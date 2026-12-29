using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class ValueFieldsFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "valueFields", EdcEnvelopeFunctions.Category, 1, 1, ["answer"],
        "Returns the names of populated value* fields present on an answer object.",
        EdcEnvelopeFunctions.CelOnlyEngines);

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var result = new List<object?>();
        if (args.Count == 0 || args[0] is not IDictionary<string, object?> map)
        {
            return result;
        }

        foreach (var field in EdcSubmissionIndex.KnownAnswerValueFields)
        {
            if (map.TryGetValue(field, out var val) && val is not null)
            {
                result.Add(field);
            }
        }

        return result;
    }
}