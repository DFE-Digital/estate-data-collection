using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Validation.Schemas;

public sealed record SchemaValidationResult(IReadOnlyList<ValidationError>? Errors = null)
{
    public bool IsValid => Errors is null || Errors.Count == 0;
}