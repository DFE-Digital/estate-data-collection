using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using Json.Schema;

namespace EstateDataCollection.Application.Abstraction.Schemas;

public interface ISchemaValidator : IInfrastructure
{
    WorkflowEngineDescriptor Descriptor =>
        new(
            "json-schema",
            "JSON Schema Validator",
            ValidationEngineKinds.StructuralSchema,
            "Structural JSON Schema validator.");

    Task<Result<SchemaValidationResult>> ValidateAsync(string payload, JsonSchema schema,
        CancellationToken cancellationToken = default);
}
