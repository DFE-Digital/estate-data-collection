using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class LocationExistsFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "locationExists", EdcEnvelopeFunctions.Category, 1, 1, ["ref"],
        "True if an entity with reference.code or businessKey == ref exists in scope (subtree for physical levels; submission-wide for record levels).");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        if (idx is null || args.Count == 0 || args[0] is not string locRef)
        {
            return false;
        }

        return idx.FindEntityByRefInScope(context?.CurrentEntityId, locRef) is not null;
    }
}