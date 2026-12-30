using EstateDataCollection.Application.Validation.Functions;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

public sealed class ElementCatalogueCodesFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "elementCatalogueCodes", EdcEnvelopeFunctions.Category, 0, 0, [],
        "Returns all element codes declared in the contract's reference-data element catalogue.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var idx = EdcEnvelopeFunctions.TryGetIndex(context);
        return idx is not null ? idx.ElementCatalogueCodes : new List<object?>();
    }
}