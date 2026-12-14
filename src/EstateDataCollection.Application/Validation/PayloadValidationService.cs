using System.Globalization;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Validation;

public sealed class PayloadValidationService(
    IBusinessLogicValidator logicValidator,
    IPipelineDispatcher pipelineDispatcher,
    IContractConsistencyAnalyser consistencyAnalyser,
    IOptions<ValidationOptions> options
) : IPayloadValidationService
{
    private readonly IBusinessLogicValidator _logicValidator =
        logicValidator ?? throw new ArgumentNullException(nameof(logicValidator));
    private readonly IPipelineDispatcher _pipelineDispatcher =
        pipelineDispatcher ?? throw new ArgumentNullException(nameof(pipelineDispatcher));
    private readonly WorkflowEngineDescriptor _consistencyDescriptor =
        (consistencyAnalyser ?? throw new ArgumentNullException(nameof(consistencyAnalyser))).Descriptor;
    private readonly ValidationOptions _options =
        (options ?? throw new ArgumentNullException(nameof(options))).Value;

    public IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredEngines()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var engines = new List<WorkflowEngineDescriptor>();

        foreach (var stepDescriptor in _pipelineDispatcher.GetRegisteredEngineDescriptors())
        {
            if (seen.Add(stepDescriptor.EngineId))
            {
                engines.Add(stepDescriptor);
            }
        }

        var ruleEngines = _logicValidator.GetRegisteredEngines();
        if (ruleEngines is { Count: > 0 })
        {
            foreach (var ruleEngine in ruleEngines)
            {
                if (seen.Add(ruleEngine.EngineId))
                {
                    engines.Add(ruleEngine);
                }
            }
        }

        if (seen.Add(_consistencyDescriptor.EngineId))
        {
            engines.Add(_consistencyDescriptor);
        }

        return engines;
    }

    public async Task<Result<IReadOnlyList<ValidationError>>> ValidatePayloadAsync(
        string rawPayloadJson,
        ResolvedSchema schema,
        bool isDraftUpdate = false,
        CancellationToken cancellationToken = default)
    {
        var report = await ValidatePayloadWithTraceAsync(rawPayloadJson, schema, isDraftUpdate, cancellationToken);
        return report.IsFailure ? report.Error : Result<IReadOnlyList<ValidationError>>.Success(report.Value.Errors);
    }

    public Task<Result<PayloadValidationReport>> ValidatePayloadWithTraceAsync(
        string rawPayloadJson,
        ResolvedSchema schema,
        bool isDraftUpdate = false,
        CancellationToken cancellationToken = default)
    {
        var operationKind = isDraftUpdate
            ? WorkflowOperationKind.SubmissionDraft
            : WorkflowOperationKind.SubmissionFinalise;

        return ValidatePayloadWithTraceAsync(
            rawPayloadJson,
            schema,
            operationKind,
            ambientFixtures: null,
            cancellationToken);
    }

    public Task<Result<PayloadValidationReport>> ValidatePayloadWithTraceAsync(
        string rawPayloadJson,
        ResolvedSchema schema,
        WorkflowOperationKind operationKind,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures = null,
        CancellationToken cancellationToken = default)
    {
        var submissionId = ExecutionScope.Current?.SubmissionId is { } id && id != Guid.Empty
            ? id
            : (Guid?)null;

        var scopeContext = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["schema.name"] = schema.Metadata.Name,
            ["schema.version"] = schema.Metadata.Version.ToString(CultureInfo.InvariantCulture),
            ["schema.group"] = schema.Metadata.Group
        };

        IEvent triggerEvent = operationKind switch
        {
            WorkflowOperationKind.SubmissionDraft => new SubmissionDraftValidatingEvent(submissionId),
            WorkflowOperationKind.SubmissionStatus => new SubmissionStatusCheckingEvent(submissionId),
            WorkflowOperationKind.SchemaVerify => new SchemaVerificationRequestedEvent(),
            _ => new SubmissionFinaliseValidatingEvent(submissionId)
        };

        var input = new PipelineRunInput(
            Schema: schema,
            RawPayloadJson: rawPayloadJson,
            Options: _options,
            SubmissionId: submissionId,
            AmbientFixtures: ambientFixtures,
            ScopeContext: scopeContext);

        return _pipelineDispatcher.RunDirectForEventAsync(triggerEvent, input, cancellationToken);
    }
}
