using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Security.Policies;
using EstateDataCollection.Application.Workflow.Bookmarks;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Workflow.Dispatch;

/// <summary>
/// Default <see cref="IPipelineDispatcher"/> coordinating <see cref="IPipelineRegistry"/>,
/// <see cref="IWorkflowRunner"/>, <see cref="IPipelineQueue"/>, <see cref="IWorkflowBookmarkStore"/>,
/// <see cref="IWorkflowContextRehydrator"/>, and ambient <see cref="ExecutionScope"/> (ADR 0028, ADR 0031).
/// </summary>
public sealed class PipelineDispatcher(
    IPipelineRegistry registry,
    IWorkflowRunner runner,
    IPipelineQueue pipelineQueue,
    IOptions<ContractGroupOptions> contractGroupOptions,
    ProcessExecutionInstrumentation processInstrumentation,
    IActorContext? actorContext = null,
    IWorkflowBookmarkStore? bookmarkStore = null,
    IEnumerable<IWorkflowContextRehydrator>? rehydrators = null,
    IActorPolicyResolver? actorPolicyResolver = null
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
    private readonly IWorkflowBookmarkStore _bookmarkStore =
        bookmarkStore ?? NullWorkflowBookmarkStore.Instance;
    private readonly Dictionary<string, IWorkflowContextRehydrator> _rehydratorsByEntityType =
        BuildRehydratorIndex(rehydrators);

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

        var mergedContext = MergeEventScopeContext(triggerEvent, input.ScopeContext);
        var enrichedInput = input with
        {
            SubmissionId = input.SubmissionId ?? (triggerEvent as PipelineEvent)?.SubmissionId,
            ScopeContext = mergedContext
        };

        return ExecuteDirectAsync(definition, enrichedInput, cancellationToken);
    }

    public Task<Result<WorkflowExecutionResult>> RunDirectContextAsync(
        string pipelineName,
        PipelineContextRunInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var definition = _registry.GetByName(pipelineName);
        if (definition is null)
        {
            return Task.FromResult(Result<WorkflowExecutionResult>.Failure(
                Error.Validation(
                    ErrorCodes.SchemaVerificationFailed.GetName(),
                    WorkflowMessages.WorkflowPipelineNotRegistered(pipelineName))));
        }

        return ExecuteDirectContextAsync(definition, input, existingBookmarkRecord: null, cancellationToken);
    }

    public Task<Result<WorkflowExecutionResult>> RunDirectContextForEventAsync(
        IEvent triggerEvent,
        PipelineContextRunInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(triggerEvent);
        ArgumentNullException.ThrowIfNull(input);

        var definition = _registry.ResolveDirectForEvent(triggerEvent.EventName);
        if (definition is null)
        {
            return Task.FromResult(Result<WorkflowExecutionResult>.Failure(
                Error.Validation(
                    ErrorCodes.SchemaVerificationFailed.GetName(),
                    WorkflowMessages.WorkflowEventNotRegistered(triggerEvent.EventName))));
        }

        var mergedContext = MergeEventScopeContext(triggerEvent, input.ScopeContext);
        var enrichedInput = input with
        {
            SubmissionId = input.SubmissionId ?? (triggerEvent as PipelineEvent)?.SubmissionId,
            ScopeContext = mergedContext
        };

        return ExecuteDirectContextAsync(definition, enrichedInput, existingBookmarkRecord: null, cancellationToken);
    }

    public async Task<Result<WorkflowExecutionResult>> ResumeAsync(
        string pipelineName,
        string correlationKey,
        IEvent? resumeEvent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipelineName);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationKey);

        var trimmedPipeline = pipelineName.Trim();
        var trimmedKey = correlationKey.Trim();

        var definition = _registry.GetByName(trimmedPipeline);
        if (definition is null)
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed.GetName(),
                WorkflowMessages.WorkflowPipelineNotRegistered(trimmedPipeline));
        }

        if (definition.Mode != WorkflowExecutionMode.Direct)
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed.GetName(),
                WorkflowMessages.WorkflowPipelineNotDirectMode(definition.Name, definition.Mode));
        }

        var bookmarkLookup = await _bookmarkStore.GetAsync(definition.Name, trimmedKey, cancellationToken);
        if (bookmarkLookup.IsFailure)
        {
            return bookmarkLookup.Error;
        }

        var record = bookmarkLookup.Value;
        if (record is null)
        {
            return Error.NotFound(
                ErrorCodes.WorkflowBookmarkNotFound,
                new { Message = WorkflowMessages.BookmarkNotFound(definition.Name, trimmedKey) });
        }

        var bookmark = record.Bookmark;
        if (bookmark.Status != WorkflowBookmarkStatus.Suspended)
        {
            return Error.Conflict(
                ErrorCodes.WorkflowBookmarkConflict,
                new { Message = WorkflowMessages.BookmarkNotSuspended(definition.Name, trimmedKey, bookmark.Status) });
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var currentTraceId = Activity.Current?.TraceId.ToString();
        if (bookmark.IsExpiredAt(nowUtc))
        {
            var expiredBookmark = bookmark.MarkTimedOut(nowUtc, traceId: currentTraceId);
            await _bookmarkStore.SaveAsync(expiredBookmark, expectedETag: record.ETag, cancellationToken);
            return Error.Conflict(
                ErrorCodes.WorkflowBookmarkExpired,
                new { Message = WorkflowMessages.BookmarkExpired(definition.Name, trimmedKey, bookmark.ExpiresAtUtc!.Value) });
        }

        if (string.IsNullOrWhiteSpace(bookmark.EntityType))
        {
            return Error.Validation(
                ErrorCodes.WorkflowRehydratorNotRegistered,
                new { Message = WorkflowMessages.BookmarkMissingEntityType(definition.Name, trimmedKey) });
        }

        if (!_rehydratorsByEntityType.TryGetValue(bookmark.EntityType.Trim(), out var rehydrator))
        {
            return Error.Validation(
                ErrorCodes.WorkflowRehydratorNotRegistered,
                new { Message = WorkflowMessages.BookmarkRehydratorNotRegistered(bookmark.EntityType) });
        }

        var rehydratedResult = await rehydrator.RehydrateAsync(bookmark, resumeEvent, cancellationToken);
        if (rehydratedResult.IsFailure)
        {
            var failedBookmark = bookmark.MarkFailed(
                executionId: ExecutionScope.Current?.ExecutionId,
                traceId: currentTraceId,
                nowUtc: DateTimeOffset.UtcNow,
                failureSummary: rehydratedResult.Error.Description ?? rehydratedResult.Error.Code);
            await _bookmarkStore.SaveAsync(failedBookmark, expectedETag: record.ETag, cancellationToken);
            return rehydratedResult.Error;
        }

        var rehydrated = rehydratedResult.Value;
        var mergedScope = new Dictionary<string, string>(StringComparer.Ordinal);
        if (bookmark.ScopeContext is { Count: > 0 })
        {
            foreach (var (k, v) in bookmark.ScopeContext)
            {
                mergedScope[k] = v;
            }
        }

        if (rehydrated.ScopeContext is { Count: > 0 })
        {
            foreach (var (k, v) in rehydrated.ScopeContext)
            {
                mergedScope[k] = v;
            }
        }

        if (resumeEvent is not null)
        {
            mergedScope["workflow.resume_event"] = resumeEvent.EventName;
        }

        mergedScope["workflow.resumed_from_step"] = bookmark.SuspendedAtStepId;

        var resumeInput = rehydrated with
        {
            OriginExecutionId = rehydrated.OriginExecutionId ?? bookmark.OriginExecutionId,
            ScopeContext = mergedScope,
            StartAtStepId = rehydrated.StartAtStepId ?? bookmark.ResumeAtStepId
        };

        return await ExecuteDirectContextAsync(definition, resumeInput, record, cancellationToken);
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

        AttachAmbientSecurityContextItems(context);

        return await _runner.RunAsync(definition, context, cancellationToken);
    }

    private async Task<Result<WorkflowExecutionResult>> ExecuteDirectContextAsync(
        WorkflowDefinition definition,
        PipelineContextRunInput input,
        WorkflowBookmarkRecord? existingBookmarkRecord,
        CancellationToken cancellationToken)
    {
        if (definition.Mode != WorkflowExecutionMode.Direct)
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed.GetName(),
                WorkflowMessages.WorkflowPipelineNotDirectMode(definition.Name, definition.Mode));
        }

        var schemaItem = input.ContextItems?.OfType<SchemaContextItem>().FirstOrDefault();
        var groupProfile = input.GroupProfile ??
            (schemaItem is not null
                ? _contractGroupOptions.ResolveProfile(schemaItem.Schema.Metadata.Group)
                : _contractGroupOptions.ResolveProfile(null));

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
        if (input.OriginExecutionId.HasValue && input.OriginExecutionId.Value != Guid.Empty)
        {
            activeScope.SetOriginExecutionId(input.OriginExecutionId.Value);
        }

        if (input.ScopeContext is { Count: > 0 })
        {
            activeScope.SetContext(input.ScopeContext);
        }

        var context = WorkflowContext.Create(
            pipelineName: definition.Name,
            operationKind: operationKind,
            options: input.Options,
            groupProfile: groupProfile,
            scopeContext: input.ScopeContext,
            errorPolicy: definition.ErrorPolicy,
            items: input.ContextItems,
            submissionId: input.SubmissionId ?? (activeScope.SubmissionId != Guid.Empty ? activeScope.SubmissionId : null));

        AttachAmbientSecurityContextItems(context);

        var executionResult = await _runner.ExecuteAsync(
            definition,
            context,
            startAtStepId: input.StartAtStepId,
            cancellationToken: cancellationToken);

        if (executionResult.IsFailure)
        {
            return executionResult.Error;
        }

        var execution = executionResult.Value;
        var currentTraceId = Activity.Current?.TraceId.ToString();

        if (execution.State is WorkflowSuspendedInfo suspended)
        {
            var nowUtc = suspended.SuspendedAtUtc;
            var bookmark = existingBookmarkRecord is not null
                ? existingBookmarkRecord.Bookmark with
                {
                    SuspendedAtStepId = suspended.SuspendedStepId,
                    ResumeAtStepId = suspended.ResumeAtStepId,
                    WaitingForEvent = suspended.WaitingForEvent,
                    EntityType = suspended.EntityType ?? existingBookmarkRecord.Bookmark.EntityType,
                    EntityRef = suspended.EntityRef ?? existingBookmarkRecord.Bookmark.EntityRef,
                    ExpiresAtUtc = suspended.ExpiresAtUtc,
                    Status = WorkflowBookmarkStatus.Suspended,
                    ResumedExecutionId = activeScope.ExecutionId,
                    ResumedTraceId = currentTraceId,
                    UpdatedAtUtc = nowUtc,
                    Reason = suspended.Reason
                }
                : new WorkflowSuspensionBookmark
                {
                    OriginExecutionId = input.OriginExecutionId ?? activeScope.ExecutionId,
                    OriginTraceId = currentTraceId,
                    PipelineName = definition.Name,
                    SuspendedAtStepId = suspended.SuspendedStepId,
                    ResumeAtStepId = suspended.ResumeAtStepId,
                    WaitingForEvent = suspended.WaitingForEvent,
                    CorrelationKey = suspended.CorrelationKey,
                    EntityType = suspended.EntityType,
                    EntityRef = suspended.EntityRef,
                    ScopeContext = input.ScopeContext is { Count: > 0 }
                        ? new Dictionary<string, string>(input.ScopeContext, StringComparer.Ordinal)
                        : null,
                    SuspendedAtUtc = nowUtc,
                    ExpiresAtUtc = suspended.ExpiresAtUtc,
                    Status = WorkflowBookmarkStatus.Suspended,
                    UpdatedAtUtc = nowUtc,
                    Reason = suspended.Reason
                };

            var saveResult = await _bookmarkStore.SaveAsync(
                bookmark,
                expectedETag: existingBookmarkRecord?.ETag,
                cancellationToken);
            if (saveResult.IsFailure)
            {
                return saveResult.Error;
            }

            execution = execution with { PersistedBookmark = saveResult.Value.Bookmark };
        }
        else if (existingBookmarkRecord is not null)
        {
            var updatedBookmark = execution.State switch
            {
                WorkflowCompletedInfo completed => existingBookmarkRecord.Bookmark.MarkResumed(
                    resumedExecutionId: activeScope.ExecutionId,
                    resumedTraceId: currentTraceId,
                    resumedPipelineName: definition.Name,
                    completedAtUtc: completed.CompletedAtUtc,
                    summary: completed.Summary),
                WorkflowFailedInfo failed => existingBookmarkRecord.Bookmark.MarkFailed(
                    executionId: activeScope.ExecutionId,
                    traceId: currentTraceId,
                    nowUtc: failed.FailedAtUtc,
                    failureSummary: failed.Summary ?? failed.Error.Description ?? failed.Error.Code,
                    resumedPipelineName: definition.Name),
                _ => existingBookmarkRecord.Bookmark
            };

            var saveResult = await _bookmarkStore.SaveAsync(
                updatedBookmark,
                expectedETag: existingBookmarkRecord.ETag,
                cancellationToken);
            if (saveResult.IsFailure)
            {
                return saveResult.Error;
            }

            execution = execution with { PersistedBookmark = saveResult.Value.Bookmark };
        }

        return execution;
    }

    private void AttachAmbientSecurityContextItems(WorkflowContext context)
    {
        if (actorContext is not null && !context.TryGetItem<ActorContextItem>(out _))
        {
            var policy = actorPolicyResolver is not null
                ? actorPolicyResolver.Resolve(actorContext)
                : actorContext.ActorPolicy ?? NullActorPolicy.Instance;
            context.SetItem(new ActorContextItem(actorContext, policy));
        }

        if (!context.TryGetItem<SubmissionSessionContextItem>(out _) &&
            ExecutionScope.Current?.TryGetExtension<SubmissionSession>(out var cachedSession) == true)
        {
            context.SetItem(new SubmissionSessionContextItem(cachedSession));
        }
    }

    private static Dictionary<string, string> MergeEventScopeContext(
        IEvent triggerEvent,
        IReadOnlyDictionary<string, string>? inputScopeContext)
    {
        var mergedContext = new Dictionary<string, string>(StringComparer.Ordinal);
        if (triggerEvent is PipelineEvent { ScopeContext.Count: > 0 } dynamicEvent)
        {
            foreach (var (key, value) in dynamicEvent.ScopeContext)
            {
                mergedContext[key] = value;
            }
        }

        if (inputScopeContext is { Count: > 0 })
        {
            foreach (var (key, value) in inputScopeContext)
            {
                mergedContext[key] = value;
            }
        }

        mergedContext["workflow.trigger_event"] = triggerEvent.EventName;
        return mergedContext;
    }

    private static Dictionary<string, IWorkflowContextRehydrator> BuildRehydratorIndex(
        IEnumerable<IWorkflowContextRehydrator>? rehydrators)
    {
        var index = new Dictionary<string, IWorkflowContextRehydrator>(StringComparer.OrdinalIgnoreCase);
        if (rehydrators is null)
        {
            return index;
        }

        foreach (var rehydrator in rehydrators)
        {
            if (rehydrator is not null && !string.IsNullOrWhiteSpace(rehydrator.EntityType))
            {
                index[rehydrator.EntityType.Trim()] = rehydrator;
            }
        }

        return index;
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
                key.Equals("cross_submission", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("files", StringComparison.OrdinalIgnoreCase))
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
                            nestedKey.Equals("cross_submission", StringComparison.OrdinalIgnoreCase) ||
                            nestedKey.Equals("files", StringComparison.OrdinalIgnoreCase))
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
