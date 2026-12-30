using System.Text.Json;
using System.Text.RegularExpressions;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using Json.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Workflow.Engines;

public class JsonSchemaNetValidator : IJsonElementSchemaValidator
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

    public Task<Result<SchemaValidationResult>> ValidateAsync(
        string payload,
        JsonSchema schema,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(payload))
        {
            return Task.FromResult<Result<SchemaValidationResult>>(Error.Validation(ErrorCodes.JsonEmptyPayload));
        }

        try
        {
            using var doc = JsonDocument.Parse(payload);
            return Task.FromResult(EvaluateRootElement(doc.RootElement, schema));
        }
        catch (JsonException ex)
        {
            _instrumentation.ValidationMalformedJson(ex.Message);
            return Task.FromResult<Result<SchemaValidationResult>>(
                Error.Validation(ErrorCodes.JsonMalformed, new { ex.Message }));
        }
    }

    public Task<Result<SchemaValidationResult>> ValidateAsync(
        JsonElement rootElement,
        JsonSchema schema,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(EvaluateRootElement(rootElement, schema));
    }

    private Result<SchemaValidationResult> EvaluateRootElement(JsonElement rootElement, JsonSchema schema)
    {
        _instrumentation.ValidationStarted();

        if (rootElement.ValueKind == JsonValueKind.Null)
        {
            return Error.Validation(ErrorCodes.JsonEmptyPayload);
        }

        EvaluationResults result;
        try
        {
            result = schema.Evaluate(rootElement, _evaluationOpts);
        }
        catch (RegexMatchTimeoutException ex)
        {
            _instrumentation.ValidationFailed(1);
            return Result<SchemaValidationResult>.Success(new SchemaValidationResult(
            [
                new ValidationError(
                    PropertyPath: "/",
                    Message: $"Schema regex pattern evaluation timed out: {ex.Message}",
                    RuleId: "pattern")
            ]));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error.Failure(ErrorCodes.SchemaContractViolation, new { ex.Message });
        }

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
}
