using System.Text.Json;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using Json.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Workflow.Engines;

public class JsonSchemaNetValidator : ISchemaValidator
{
    private readonly JsonSchemaNetValidatorInstrumentation _instrumentation;
    private readonly EvaluationOptions _evaluationOpts;

    public JsonSchemaNetValidator(
        JsonSchemaNetValidatorInstrumentation instrumentation,
        IOptions<ValidationOptions> options)
    {
        ArgumentNullException.ThrowIfNull(instrumentation);
        ArgumentNullException.ThrowIfNull(options);

        _instrumentation = instrumentation;
        var validationOptions = options.Value;

        Descriptor = new WorkflowEngineDescriptor(
            EngineId: "json-schema",
            DisplayName: WorkflowMessages.JsonSchemaNetDisplayName,
            Kind: ValidationEngineKinds.StructuralSchema,
            Description: WorkflowMessages.JsonSchemaNetDescription(validationOptions.RequireFormatValidation));

        _evaluationOpts = new EvaluationOptions
        {
            OutputFormat = OutputFormat.List,
            RequireFormatValidation = validationOptions.RequireFormatValidation
        };
    }

    public WorkflowEngineDescriptor Descriptor { get; }

    public async Task<Result<SchemaValidationResult>> ValidateAsync(string payload, JsonSchema schema,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return Error.Validation(ErrorCodes.JsonEmptyPayload);
        }

        try
        {
            _instrumentation.ValidationStarted();
            using var doc = JsonDocument.Parse(payload);

            if (doc.RootElement.ValueKind == JsonValueKind.Null)
            {
                return Error.Validation(ErrorCodes.JsonEmptyPayload);
            }
            
            var result = schema.Evaluate(doc.RootElement, _evaluationOpts);

            if (result.IsValid)
            {
                _instrumentation.ValidationPassed();
                return Result<SchemaValidationResult>.Success(new SchemaValidationResult());
            }

            var rootErrors = result.Errors?
                .Select(e => new ValidationError(
                    PropertyPath: result.InstanceLocation.ToString(),
                    Message: e.Value,
                    RuleId: e.Key)) ?? [];

            var detailErrors = (result.Details ?? [])
                .Where(d => d.Errors is { Count: > 0 })
                .SelectMany(d => d.Errors!
                    .Select(e => new ValidationError(
                        PropertyPath: d.InstanceLocation.ToString(),
                        Message: e.Value,
                        RuleId: e.Key)));

            var validationErrors = rootErrors
                .Concat(detailErrors)
                .Distinct()
                .ToList();
            
            _instrumentation.ValidationFailed(validationErrors.Count);
            return Result<SchemaValidationResult>.Success(new SchemaValidationResult(validationErrors));
        }
        catch (Exception ex)
        {
            _instrumentation.ValidationMalformedJson(ex.Message);
            return Error.Validation(ErrorCodes.JsonMalformed, new { ex.Message });
        }
    }
}
