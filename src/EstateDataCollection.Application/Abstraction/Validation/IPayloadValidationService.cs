using System.Text.Json.Nodes;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Validation;

public interface IPayloadValidationService : IApplication
{
    IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredEngines()
    {
        return [];
    }

    Task<Result<IReadOnlyList<ValidationError>>> ValidatePayloadAsync(
        string rawPayloadJson,
        ResolvedSchema schema,
        bool isDraftUpdate = false,
        CancellationToken cancellationToken = default);

    async Task<Result<PayloadValidationReport>> ValidatePayloadWithTraceAsync(
        string rawPayloadJson,
        ResolvedSchema schema,
        bool isDraftUpdate = false,
        CancellationToken cancellationToken = default)
    {
        var result = await ValidatePayloadAsync(rawPayloadJson, schema, isDraftUpdate, cancellationToken);
        return result.IsFailure
            ? result.Error
            : new PayloadValidationReport(result.Value, []);
    }

    Task<Result<PayloadValidationReport>> ValidatePayloadWithTraceAsync(
        string rawPayloadJson,
        ResolvedSchema schema,
        WorkflowOperationKind operationKind,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures = null,
        CancellationToken cancellationToken = default)
    {
        return ValidatePayloadWithTraceAsync(
            rawPayloadJson,
            schema,
            operationKind == WorkflowOperationKind.SubmissionDraft,
            cancellationToken);
    }
}
