using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Workflow.Dispatch;

/// <summary>
/// Default <see cref="IPipelineDispatcher"/> coordinating <see cref="IPipelineRegistry"/>,
/// <see cref="IWorkflowRunner"/>, <see cref="IPipelineQueue"/>, and ambient <see cref="ExecutionScope"/>.
/// </summary>
public sealed class PipelineDispatcher(
    IPipelineRegistry registry,
    IWorkflowRunner runner,
    IPipelineQueue pipelineQueue,
    IOptions<ContractGroupOptions> contractGroupOptions,
    ProcessExecutionInstrumentation processInstrumentation,
    IActorContext? actorContext = null
) : IPipelineDispatcher
{
    private static readonly JsonSerializerOptions EventJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IPipelineRegistry _registry =
        registry ?? throw new ArgumentNullException(nameof(registry));
    private readonly IWorkflowRunner _runner =
        runner ?? throw new ArgumentNullException(nameof(runner));
    private readonly IPipelineQueue _pipelineQueue =
        pipelineQueue ?? throw new ArgumentNullException(nameof(pipelineQueue));
    private readonly ContractGroupOptions _contractGroupOptions =
        (contractGroupOptions ?? throw new ArgumentNullException(nameof(contractGroupOptions))).Value;
    private readonly ProcessExecutionInstrumentation _processInstrumentation =
        processInstrumentation ?? throw new ArgumentNullException(nameof(processInstrumentation));

    public IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredEngineDescriptors() =>
        _runner.GetRegisteredEngineDescriptors();

    public IReadOnlyList<IWorkflowStep> GetRegisteredSteps() =>
        _runner.GetRegisteredSteps();

    public IReadOnlyList<WorkflowDefinition> GetRegisteredDefinitions() =>
        _registry.GetAll();

    public Task<Result<PayloadValidationReport>> RunDirectAsync(
        string pipelineName,
        PipelineRunInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var definition = _registry.GetByName(pipelineName);
        if (definition is null)
        {
            return Task.FromResult(Result<PayloadValidationReport>.Failure(
                Error.Validation(
                    ErrorCodes.SchemaVerificationFailed.GetName(),
                    WorkflowMessages.WorkflowPipelineNotRegistered(pipelineName))));
        }

        return ExecuteDirectAsync(definition, input, cancellationToken);
    }

    public Task<Result<PayloadValidationReport>> RunDirectForEventAsync(
        IEvent triggerEvent,
        PipelineRunInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerEvent);
        ArgumentNullException.ThrowIfNull(input);

        var definition = _registry.ResolveDirectForEvent(triggerEvent.EventName);
        if (definition is null)
        {
            return Task.FromResult(Result<PayloadValidationReport>.Failure(
                Error.Validation(
                    ErrorCodes.SchemaVerificationFailed.GetName(),
                    WorkflowMessages.WorkflowEventNotRegistered(triggerEvent.EventName))));
        }

        var mergedContext = new Dictionary<string, string>(StringComparer.Ordinal);
        if (triggerEvent is PipelineEvent { ScopeContext.Count: > 0 } dynamicEvent)
        {
            foreach (var (key, value) in dynamicEvent.ScopeContext)
            {
                mergedContext[key] = value;
            }
        }

        if (input.ScopeContext is { Count: > 0 })
        {
            foreach (var (key, value) in input.ScopeContext)
            {
                mergedContext[key] = value;
            }
        }

        mergedContext["workflow.trigger_event"] = triggerEvent.EventName;

        var enrichedInput = input with
        {
            SubmissionId = input.SubmissionId ?? (triggerEvent as PipelineEvent)?.SubmissionId,
            ScopeContext = mergedContext
        };

        return ExecuteDirectAsync(definition, enrichedInput, cancellationToken);
    }

    public async Task<Result<PipelineDispatchReceipt>> DispatchEventAsync(
        IEvent triggerEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerEvent);

        var subscribers = _registry.ResolveQueuedForEvent(triggerEvent.EventName);

        var originExecutionId = ExecutionScope.Current?.ExecutionId ?? Guid.CreateVersion7();
        if (subscribers.Count == 0)
        {
            return new PipelineDispatchReceipt(originExecutionId, triggerEvent.EventName, []);
        }

        var enqueued = new List<string>(subscribers.Count);
        foreach (var definition in subscribers)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var message = BuildRunMessage(definition, triggerEvent, originExecutionId);
            var enqueueResult = await _pipelineQueue.EnqueueAsync(message, cancellationToken);
            if (enqueueResult.IsFailure)
            {
                return enqueueResult.Error;
            }

            enqueued.Add(definition.Name);
        }

        ExecutionScope.Current?.SetContext("workflow.enqueued_pipelines", string.Join(",", enqueued));
        return new PipelineDispatchReceipt(originExecutionId, triggerEvent.EventName, enqueued);
    }

    public async Task<Result<PipelineDispatchReceipt>> EnqueueAsync(
        string pipelineName,
        IEvent triggerEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerEvent);

        var definition = _registry.GetByName(pipelineName);
        if (definition is null)
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed.GetName(),
                WorkflowMessages.WorkflowPipelineNotRegistered(pipelineName));
        }

        var originExecutionId = ExecutionScope.Current?.ExecutionId ?? Guid.CreateVersion7();
        var message = BuildRunMessage(definition, triggerEvent, originExecutionId);
        var enqueueResult = await _pipelineQueue.EnqueueAsync(message, cancellationToken);
        if (enqueueResult.IsFailure)
        {
            return enqueueResult.Error;
        }

        ExecutionScope.Current?.SetContext("workflow.enqueued_pipelines", definition.Name);
        return new PipelineDispatchReceipt(originExecutionId, triggerEvent.EventName, [definition.Name]);
    }

    private async Task<Result<PayloadValidationReport>> ExecuteDirectAsync(
        WorkflowDefinition definition,
        PipelineRunInput input,
        CancellationToken cancellationToken)
    {
        if (definition.Mode != WorkflowExecutionMode.Direct)
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed.GetName(),
                WorkflowMessages.WorkflowPipelineNotDirectMode(definition.Name, definition.Mode));
        }

        var groupProfile = input.GroupProfile ?? _contractGroupOptions.ResolveProfile(input.Schema.Metadata.Group);
        var operationKind = definition.OperationKind ?? WorkflowOperationKind.SubmissionFinalise;
        var triggerKind = operationKind == WorkflowOperationKind.SchemaVerify
            ? ExecutionTriggerKind.Verification
            : ExecutionTriggerKind.Pipeline;

        var ambientScope = ExecutionScope.Current;
        using var ownedScope = ambientScope is null
            ? ExecutionScope.Start(
                action: definition.Name,
                submissionId: input.SubmissionId ?? Guid.Empty,
                instrumentation: _processInstrumentation,
                initialCapacity: definition.Steps.Count,
                actorContext: actorContext,
                triggerKind: triggerKind,
                pipelineName: definition.Name,
                context: input.ScopeContext)
            : null;

        var activeScope = ambientScope ?? ownedScope!;
        activeScope.SetPipeline(definition.Name);
        if (input.ScopeContext is { Count: > 0 })
        {
            activeScope.SetContext(input.ScopeContext);
        }

        var context = new WorkflowContext(
            operationKind: operationKind,
            schema: input.Schema,
            rawPayloadJson: input.RawPayloadJson,
            options: input.Options,
            submissionId: input.SubmissionId ?? (activeScope.SubmissionId != Guid.Empty ? activeScope.SubmissionId : null),
            ambientFixtures: input.AmbientFixtures,
            pipelineName: definition.Name,
            groupProfile: groupProfile,
            scopeContext: input.ScopeContext,
            errorPolicy: definition.ErrorPolicy);

        if (input.AmbientFixtures is { Count: > 0 })
        {
            SeedCustomAmbientFixtures(context, input.AmbientFixtures);
        }

        if (input.ContextItems is { Count: > 0 })
        {
            foreach (var item in input.ContextItems)
            {
                if (item is not null)
                {
                    context.SetItem(item);
                }
            }
        }

        return await _runner.RunAsync(definition, context, cancellationToken);
    }

    private PipelineRunMessage BuildRunMessage(
        WorkflowDefinition definition,
        IEvent triggerEvent,
        Guid originExecutionId)
    {
        var mergedContext = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ExecutionScope.Current?.Context is { Count: > 0 } ambientContext)
        {
            foreach (var (key, value) in ambientContext)
            {
                mergedContext[key] = value;
            }
        }

        var dynamicEvent = triggerEvent as PipelineEvent;
        if (dynamicEvent?.ScopeContext is { Count: > 0 })
        {
            foreach (var (key, value) in dynamicEvent.ScopeContext)
            {
                mergedContext[key] = value;
            }
        }

        var submissionId = dynamicEvent?.SubmissionId ??
            (ExecutionScope.Current?.SubmissionId is { } id && id != Guid.Empty ? id : null);

        var payloadJson = dynamicEvent is not null
            ? dynamicEvent.PayloadJson
            : JsonSerializer.Serialize(triggerEvent, triggerEvent.GetType(), EventJsonOptions);

        return new PipelineRunMessage(
            ExecutionId: Guid.CreateVersion7(),
            OriginExecutionId: originExecutionId,
            PipelineName: definition.Name,
            TriggerName: triggerEvent.EventName,
            PayloadJson: payloadJson,
            SubmissionId: submissionId,
            ScopeContext: mergedContext.Count > 0 ? mergedContext : null,
            ActorDisplay: actorContext?.IsAuthenticated == true ? actorContext.AuditActorDisplay : null,
            ParentTraceParent: Activity.Current?.Id);
    }

    private static void SeedCustomAmbientFixtures(
        WorkflowContext context,
        IReadOnlyDictionary<string, JsonNode?> fixtures)
    {
        foreach (var (key, value) in fixtures)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            if (key.Equals("cde", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("reference", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("cross_submission", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (key.Equals("ambient", StringComparison.OrdinalIgnoreCase))
            {
                if (value is JsonObject ambientObj)
                {
                    JsonObject? customAmbient = null;
                    foreach (var (nestedKey, nestedVal) in ambientObj)
                    {
                        if (nestedKey.Equals("cde", StringComparison.OrdinalIgnoreCase) ||
                            nestedKey.Equals("reference", StringComparison.OrdinalIgnoreCase) ||
                            nestedKey.Equals("cross_submission", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        customAmbient ??= new JsonObject();
                        customAmbient[nestedKey] = nestedVal?.DeepClone();
                    }

                    if (customAmbient is not null)
                    {
                        context.AmbientContext["ambient"] = customAmbient;
                    }
                }

                continue;
            }

            context.AmbientContext[key] = value?.DeepClone();
        }
    }
}
