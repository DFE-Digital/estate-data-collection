using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Common.Telemetry;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Logging.Abstractions;

namespace EstateDataCollection.Application.Execution;

/// <summary>
/// Request-scoped pre-merged draft snapshot passed from <c>UpdateSubmissionUseCase</c> to
/// <c>ISubmissionInfrastructure.SaveDraftPayloadAsync</c> via <see cref="ExecutionScope"/> so
/// draft persistence avoids re-downloading and re-merging all historical draft chunks.
/// </summary>
public sealed record PrecomputedDraftSnapshot(
    Guid SubmissionId,
    string RawChunkJson,
    string MergedSnapshotJson);

/// <summary>
/// Pipeline-agnostic ambient execution scope coordinating step timing, OpenTelemetry spans and metrics,
/// structured instrumentation logging, actor attribution, flexible run-specific context metadata,
/// and optional domain audit persistence (such as submission audit trails).
/// </summary>
public sealed class ExecutionScope : IDisposable
{
    private static readonly AsyncLocal<ExecutionScope?> CurrentScope = new();

    private static readonly ProcessExecutionInstrumentation DefaultInstrumentation =
        new(NullLogger<ProcessExecutionInstrumentation>.Instance);

    private readonly List<SubmissionProcessExecution> _processes;
    private readonly Dictionary<string, string> _context = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, object> _extensions = [];
    private readonly ProcessExecutionInstrumentation _instrumentation;
    private readonly ISubmissionAuditStore? _auditStore;
    private readonly IActorContext? _actorContext;
    private readonly Activity? _rootActivity;
    private readonly ExecutionScope? _previousScope;
    private bool _isAuditEnabled;
    private bool _auditSuppressed;

    private ExecutionScope(
        Guid executionId,
        Guid submissionId,
        string action,
        ExecutionTriggerKind triggerKind,
        string? pipelineName,
        IReadOnlyDictionary<string, string>? initialContext,
        ProcessExecutionInstrumentation? instrumentation,
        ISubmissionAuditStore? auditStore,
        IActorContext? actorContext,
        int initialCapacity)
    {
        ExecutionId = executionId == Guid.Empty ? Guid.CreateVersion7() : executionId;
        SubmissionId = submissionId;
        Action = action;
        TriggerKind = triggerKind;
        PipelineName = string.IsNullOrWhiteSpace(pipelineName) ? null : pipelineName.Trim();
        _instrumentation = instrumentation ?? DefaultInstrumentation;
        _auditStore = auditStore;
        _actorContext = actorContext;
        _processes = new List<SubmissionProcessExecution>(initialCapacity);

        var spanPrefix = triggerKind switch
        {
            ExecutionTriggerKind.Pipeline => "Pipeline",
            ExecutionTriggerKind.Verification => "Verify",
            ExecutionTriggerKind.Event => "Event",
            ExecutionTriggerKind.Queue => "Queue",
            _ => "Execution"
        };

        var rootSpanName = !string.IsNullOrWhiteSpace(PipelineName) &&
                           triggerKind is ExecutionTriggerKind.Pipeline or ExecutionTriggerKind.Queue
            ? $"{spanPrefix}:{PipelineName}"
            : $"{spanPrefix}:{action}";

        _rootActivity = EstateDataCollectionTelemetry.ApplicationActivitySource.StartActivity(rootSpanName);
        if (_rootActivity is not null)
        {
            _rootActivity.SetTag("execution.id", ExecutionId.ToString());
            _rootActivity.SetTag("execution.action", action);
            _rootActivity.SetTag("execution.trigger_kind", triggerKind.ToString());

            if (!string.IsNullOrWhiteSpace(PipelineName))
            {
                _rootActivity.SetTag("workflow.pipeline", PipelineName);
            }

            if (submissionId != Guid.Empty)
            {
                _rootActivity.SetTag("submission.id", submissionId.ToString());
            }

            if (actorContext?.IsAuthenticated == true)
            {
                if (!string.IsNullOrWhiteSpace(actorContext.ActorId))
                {
                    _rootActivity.SetTag("actor.id", actorContext.ActorId);
                }

                _rootActivity.SetTag("actor.auth_type", actorContext.AuthenticationType);
                if (!string.IsNullOrWhiteSpace(actorContext.SubscriptionId))
                {
                    _rootActivity.SetTag("actor.subscription_id", actorContext.SubscriptionId);
                }
            }
        }

        if (initialContext is { Count: > 0 })
        {
            SetContext(initialContext);
        }

        _previousScope = CurrentScope.Value;
        CurrentScope.Value = this;
    }

    public static ExecutionScope? Current => CurrentScope.Value;

    public Guid ExecutionId { get; }
    public Guid SubmissionId { get; private set; }
    public string Action { get; }
    public ExecutionTriggerKind TriggerKind { get; }
    public string? PipelineName { get; private set; }
    public IReadOnlyDictionary<string, string> Context => _context;
    public IReadOnlyList<SubmissionProcessExecution> Processes => _processes;

    public bool IsAuditEnabled => _isAuditEnabled && !_auditSuppressed;
    public bool IsAuditSuppressed => _auditSuppressed;
    public string? SchemaName { get; private set; }
    public int? SchemaVersion { get; private set; }
    public SubmissionAuditOutcomeStatus? OutcomeStatus { get; private set; }
    public int? HttpStatus { get; private set; }
    public SubmissionAuditOutcomeStatus? FailureOutcomeStatus { get; private set; }
    public string? Message { get; private set; }
    public IReadOnlyList<ValidationError>? ValidationErrors { get; private set; }
    public SubmissionAuditIdentifier? Identifier { get; private set; }
    public IReadOnlyDictionary<string, string>? Details { get; private set; }

    public static ExecutionScope Start(
        string action,
        Guid submissionId = default,
        ProcessExecutionInstrumentation? instrumentation = null,
        ISubmissionAuditStore? auditStore = null,
        int initialCapacity = 8,
        IActorContext? actorContext = null,
        ExecutionTriggerKind triggerKind = ExecutionTriggerKind.Internal,
        string? pipelineName = null,
        IReadOnlyDictionary<string, string>? context = null,
        Guid executionId = default)
    {
        return new ExecutionScope(
            executionId,
            submissionId,
            action,
            triggerKind,
            pipelineName,
            context,
            instrumentation,
            auditStore,
            actorContext,
            initialCapacity);
    }

    public static Task<Result<T>> StepAsync<T>(
        SubmissionProcessDescriptor descriptor,
        Func<Task<Result<T>>> operation,
        Func<T, ProcessStepDetails>? describeSuccess = null,
        Func<Error, ProcessStepDetails>? describeFailure = null,
        string? engineOverride = null,
        string? runtimeAddress = null)
    {
        return Current is { } scope
            ? scope.ExecuteAsync(descriptor, operation, describeSuccess, describeFailure, engineOverride, runtimeAddress)
            : operation();
    }

    /// <summary>
    /// Returns a cached extension of type <typeparamref name="T"/> from the active
    /// <see cref="ExecutionScope"/> when present (and matching <paramref name="matches"/>),
    /// or runs <paramref name="loader"/> once via <see cref="StepAsync{T}"/>, caches it on the
    /// active scope, and invokes <paramref name="onLoaded"/>.
    /// </summary>
    public static async Task<Result<T>> GetOrLoadAsync<T>(
        SubmissionProcessDescriptor descriptor,
        Func<Task<Result<T>>> loader,
        Func<T, bool>? matches = null,
        Func<T, ProcessStepDetails>? describeSuccess = null,
        Action<ExecutionScope, T>? onLoaded = null)
        where T : class
    {
        if (Current is { } scope &&
            scope.TryGetExtension<T>(out var cached) &&
            (matches is null || matches(cached)))
        {
            return Result<T>.Success(cached);
        }

        var result = await StepAsync(descriptor, loader, describeSuccess);
        if (result.IsFailure)
        {
            return result.Error;
        }

        if (Current is { } currentScope)
        {
            currentScope.SetExtension(result.Value);
            onLoaded?.Invoke(currentScope, result.Value);
        }

        return result;
    }

    /// <summary>
    /// Loads, caches, and attaches audit context for a <see cref="SubmissionSession"/> once
    /// across pre-execution security guards and the inner use case.
    /// </summary>
    public static Task<Result<SubmissionSession>> GetOrLoadAsync(
        Guid submissionId,
        ISubmissionInfrastructure infrastructure,
        ISubmissionEvaluationService evaluationService,
        CancellationToken cancellationToken,
        bool useFinalisedLabel = false)
    {
        return GetOrLoadAsync(
            SubmissionProcessCatalog.GetSession,
            () => infrastructure.GetSessionAsync(submissionId, cancellationToken),
            matches: cached => cached.SubmissionId == submissionId,
            describeSuccess: loaded => new ProcessStepDetails(
                Summary: loaded.IsFinalised
                    ? (useFinalisedLabel ? SubmissionMessages.SessionFinalised : SubmissionMessages.SessionAlreadyFinalised)
                    : SubmissionMessages.DraftSessionLoaded),
            onLoaded: (scope, session) => scope.SetSubmissionContext(
                session,
                evaluationService.BuildAuditIdentifier(session)));
    }

    public static Task<Result> StepAsync(
        SubmissionProcessDescriptor descriptor,
        Func<Task<Result>> operation,
        Func<ProcessStepDetails>? describeSuccess = null,
        Func<Error, ProcessStepDetails>? describeFailure = null,
        string? engineOverride = null,
        string? runtimeAddress = null)
    {
        return Current is { } scope
            ? scope.ExecuteAsync(descriptor, operation, describeSuccess, describeFailure, engineOverride, runtimeAddress)
            : operation();
    }

    public static Result<T> StepResultSync<T>(
        SubmissionProcessDescriptor descriptor,
        Func<Result<T>> operation,
        Func<T, ProcessStepDetails>? describeSuccess = null,
        Func<Error, ProcessStepDetails>? describeFailure = null,
        string? engineOverride = null,
        string? runtimeAddress = null)
    {
        return Current is { } scope
            ? scope.ExecuteResultSync(descriptor, operation, describeSuccess, describeFailure, engineOverride, runtimeAddress)
            : operation();
    }

    public static T StepSync<T>(
        SubmissionProcessDescriptor descriptor,
        Func<T> operation,
        Func<T, ProcessStepDetails> describe,
        string? engineOverride = null,
        string? runtimeAddress = null)
    {
        return Current is { } scope
            ? scope.ExecuteSync(descriptor, operation, describe, engineOverride, runtimeAddress)
            : operation();
    }

    public void SetOriginExecutionId(Guid originExecutionId)
    {
        if (originExecutionId == Guid.Empty)
        {
            return;
        }

        SetContext("execution.origin_id", originExecutionId.ToString());
    }

    public void SetPipeline(string pipelineName)
    {
        if (string.IsNullOrWhiteSpace(pipelineName))
        {
            return;
        }

        PipelineName = pipelineName.Trim();
        _rootActivity?.SetTag("workflow.pipeline", PipelineName);
    }

    public void SetContext(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        var trimmedKey = key.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            _context.Remove(trimmedKey);
            return;
        }

        var trimmedValue = value.Trim();
        _context[trimmedKey] = trimmedValue;
        _rootActivity?.SetTag(trimmedKey, trimmedValue);
    }

    public void SetContext(IReadOnlyDictionary<string, string> context)
    {
        if (context is not { Count: > 0 })
        {
            return;
        }

        foreach (var (key, value) in context)
        {
            SetContext(key, value);
        }
    }

    public void SetExtension<T>(T extension) where T : class
    {
        ArgumentNullException.ThrowIfNull(extension);
        _extensions[typeof(T)] = extension;
    }

    public bool RemoveExtension<T>() where T : class
    {
        return _extensions.Remove(typeof(T));
    }

    public bool TryGetExtension<T>([NotNullWhen(true)] out T? extension) where T : class
    {
        if (_extensions.TryGetValue(typeof(T), out var raw) && raw is T typed)
        {
            extension = typed;
            return true;
        }

        extension = null;
        return false;
    }

    public T? GetExtension<T>() where T : class
    {
        return TryGetExtension<T>(out var extension) ? extension : null;
    }

    public void SetSubmissionId(Guid submissionId)
    {
        SubmissionId = submissionId;
        if (submissionId != Guid.Empty)
        {
            _rootActivity?.SetTag("submission.id", submissionId.ToString());
        }
    }

    public void SetSubmissionContext(SubmissionSession session, SubmissionAuditIdentifier? identifier = null)
    {
        if (SubmissionId == Guid.Empty && session.SubmissionId != Guid.Empty)
        {
            SetSubmissionId(session.SubmissionId);
        }

        SchemaName = session.SchemaName;
        SchemaVersion = session.EffectiveSchemaVersion;
        SetContext("schema.name", session.SchemaName);
        SetContext("schema.version", session.EffectiveSchemaVersion.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(session.SchemaGroup))
        {
            SetContext("schema.group", session.SchemaGroup);
        }

        if (identifier is not null)
        {
            Identifier = identifier;
        }

        _isAuditEnabled = true;
    }

    /// <summary>
    /// Suppresses durable submission audit persistence for this execution scope (e.g., to honour
    /// <c>Files:ReadAuditMode</c> on read-only or <c>304 Not Modified</c> requests) while retaining
    /// OpenTelemetry tracing and instrumentation logs.
    /// </summary>
    public void SuppressAudit()
    {
        _auditSuppressed = true;
    }

    public void SetResolvedSchema(int version, string? semanticVersion)
    {
        SchemaVersion = version;
        _rootActivity?.SetTag("schema.version", version);
        _context["schema.version"] = version.ToString(CultureInfo.InvariantCulture);

        var merged = Details is not null
            ? new Dictionary<string, string>(Details, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        merged["resolvedSchemaVersion"] = version.ToString(CultureInfo.InvariantCulture);

        if (!string.IsNullOrWhiteSpace(semanticVersion))
        {
            var trimmed = semanticVersion.Trim();
            _rootActivity?.SetTag("schema.semantic_version", trimmed);
            _context["schema.semantic_version"] = trimmed;
            merged["resolvedSemanticVersion"] = trimmed;
        }
        else
        {
            _context.Remove("schema.semantic_version");
            merged.Remove("resolvedSemanticVersion");
        }

        Details = merged;
    }

    public void SetAuditContext(
        SubmissionAuditIdentifier? identifier = null,
        IReadOnlyList<ValidationError>? validationErrors = null,
        string? message = null,
        SubmissionAuditOutcomeStatus? failureOutcomeStatus = null,
        IReadOnlyDictionary<string, string>? details = null)
    {
        if (identifier is not null)
        {
            Identifier = identifier;
        }

        if (validationErrors is not null)
        {
            ValidationErrors = validationErrors;
        }

        if (message is not null)
        {
            Message = message;
        }

        if (failureOutcomeStatus is not null)
        {
            FailureOutcomeStatus = failureOutcomeStatus;
        }

        if (details is not null)
        {
            Details = MergeDetails(Details, details);
        }
    }

    public void SetAuditOutcome(
        SubmissionAuditOutcomeStatus outcomeStatus,
        int httpStatus = 200,
        string? message = null,
        IReadOnlyList<ValidationError>? validationErrors = null,
        SubmissionAuditIdentifier? identifier = null,
        IReadOnlyDictionary<string, string>? details = null)
    {
        OutcomeStatus = outcomeStatus;
        HttpStatus = httpStatus;
        Message = message;
        if (validationErrors is not null)
        {
            ValidationErrors = validationErrors;
        }

        if (identifier is not null)
        {
            Identifier = identifier;
        }

        if (details is not null)
        {
            Details = MergeDetails(Details, details);
        }
    }

    public void MarkRootFailed(Error error)
    {
        if (!string.IsNullOrWhiteSpace(error.Code))
        {
            _rootActivity?.SetTag("error.code", error.Code);
        }

        _rootActivity?.SetStatus(ActivityStatusCode.Error, error.Description ?? error.Code);
    }

    public async Task<Result<T>> ExecuteAsync<T>(
        SubmissionProcessDescriptor descriptor,
        Func<Task<Result<T>>> operation,
        Func<T, ProcessStepDetails>? describeSuccess = null,
        Func<Error, ProcessStepDetails>? describeFailure = null,
        string? engineOverride = null,
        string? runtimeAddress = null)
    {
        using var activity = StartStepActivity(descriptor, engineOverride, runtimeAddress);
        var startTimestamp = Stopwatch.GetTimestamp();

        Result<T> result;
        try
        {
            result = await operation();
        }
        catch (Exception ex)
        {
            var failedDurationMs = (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            var failureDetails = new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Failed,
                Summary: ex.Message,
                ErrorCode: ex.GetType().Name);
            RecordStep(descriptor, failureDetails, failedDurationMs, engineOverride, activity, ex.GetType().Name, errors: null, runtimeAddress);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }

        var durationMs = (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
        var details = result.IsSuccess
            ? describeSuccess?.Invoke(result.Value) ?? new ProcessStepDetails()
            : describeFailure?.Invoke(result.Error) ?? new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Failed,
                Summary: result.Error.Description ?? result.Error.Code);

        var errorCode = details.ErrorCode ?? (result.IsFailure ? result.Error.Code : null);
        var errors = details.Errors ?? (result.IsFailure ? MapErrorToIssues(result.Error) : null);

        RecordStep(descriptor, details, durationMs, engineOverride, activity, errorCode, errors, runtimeAddress);
        return result;
    }

    public async Task<Result> ExecuteAsync(
        SubmissionProcessDescriptor descriptor,
        Func<Task<Result>> operation,
        Func<ProcessStepDetails>? describeSuccess = null,
        Func<Error, ProcessStepDetails>? describeFailure = null,
        string? engineOverride = null,
        string? runtimeAddress = null)
    {
        using var activity = StartStepActivity(descriptor, engineOverride, runtimeAddress);
        var startTimestamp = Stopwatch.GetTimestamp();

        Result result;
        try
        {
            result = await operation();
        }
        catch (Exception ex)
        {
            var failedDurationMs = (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            var failureDetails = new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Failed,
                Summary: ex.Message,
                ErrorCode: ex.GetType().Name);
            RecordStep(descriptor, failureDetails, failedDurationMs, engineOverride, activity, ex.GetType().Name, errors: null, runtimeAddress);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }

        var durationMs = (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
        var details = result.IsSuccess
            ? describeSuccess?.Invoke() ?? new ProcessStepDetails()
            : describeFailure?.Invoke(result.Error) ?? new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Failed,
                Summary: result.Error.Description ?? result.Error.Code);

        var errorCode = details.ErrorCode ?? (result.IsFailure ? result.Error.Code : null);
        var errors = details.Errors ?? (result.IsFailure ? MapErrorToIssues(result.Error) : null);

        RecordStep(descriptor, details, durationMs, engineOverride, activity, errorCode, errors, runtimeAddress);
        return result;
    }

    public Result<T> ExecuteResultSync<T>(
        SubmissionProcessDescriptor descriptor,
        Func<Result<T>> operation,
        Func<T, ProcessStepDetails>? describeSuccess = null,
        Func<Error, ProcessStepDetails>? describeFailure = null,
        string? engineOverride = null,
        string? runtimeAddress = null)
    {
        using var activity = StartStepActivity(descriptor, engineOverride, runtimeAddress);
        var startTimestamp = Stopwatch.GetTimestamp();

        var result = operation();

        var durationMs = (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
        var details = result.IsSuccess
            ? describeSuccess?.Invoke(result.Value) ?? new ProcessStepDetails()
            : describeFailure?.Invoke(result.Error) ?? new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Failed,
                Summary: result.Error.Description ?? result.Error.Code);

        var errorCode = details.ErrorCode ?? (result.IsFailure ? result.Error.Code : null);
        var errors = details.Errors ?? (result.IsFailure ? MapErrorToIssues(result.Error) : null);

        RecordStep(descriptor, details, durationMs, engineOverride, activity, errorCode, errors, runtimeAddress);
        return result;
    }

    public T ExecuteSync<T>(
        SubmissionProcessDescriptor descriptor,
        Func<T> operation,
        Func<T, ProcessStepDetails> describe,
        string? engineOverride = null,
        string? runtimeAddress = null)
    {
        using var activity = StartStepActivity(descriptor, engineOverride, runtimeAddress);
        var startTimestamp = Stopwatch.GetTimestamp();

        var value = operation();

        var durationMs = (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
        var details = describe(value);

        RecordStep(descriptor, details, durationMs, engineOverride, activity, details.ErrorCode, details.Errors, runtimeAddress);
        return value;
    }

    public void RecordSkipped(
        SubmissionProcessDescriptor descriptor,
        int? itemCount = null,
        string? summary = null,
        string? engineOverride = null,
        string? runtimeAddress = null)
    {
        RecordStep(
            descriptor,
            new ProcessStepDetails(SubmissionProcessOutcome.Skipped, itemCount, summary, engineOverride),
            durationMs: 0,
            engineOverride,
            activity: null,
            errorCode: null,
            errors: null,
            runtimeAddress: runtimeAddress);
    }

    public void RecordAwaitingExternal(
        SubmissionProcessDescriptor descriptor,
        string waitingForEvent,
        string correlationKey,
        long durationMs = 0,
        string? summary = null,
        string? engineOverride = null,
        string? runtimeAddress = null)
    {
        SetContext("workflow.waiting_for_event", waitingForEvent);
        SetContext("workflow.correlation_key", correlationKey);

        RecordStep(
            descriptor,
            new ProcessStepDetails(SubmissionProcessOutcome.AwaitingExternal, ItemCount: 1, Summary: summary, EngineOverride: engineOverride),
            durationMs: durationMs,
            engineOverride,
            activity: null,
            errorCode: null,
            errors: null,
            runtimeAddress: runtimeAddress);
    }

    public void ImportProcesses(IEnumerable<SubmissionProcessExecution> processes)
    {
        var label = FormatScopeContextLabel();
        foreach (var process in processes)
        {
            _processes.Add(process);
            _instrumentation.RecordProcess(label, Action, PipelineName, TriggerKind, process);
        }
    }

    public async Task RecordAuditAsync(
        string? schemaName,
        int? schemaVersion,
        SubmissionAuditOutcomeStatus outcomeStatus,
        int httpStatus,
        string? errorCode = null,
        string? message = null,
        IReadOnlyList<ValidationError>? validationErrors = null,
        SubmissionAuditIdentifier? identifier = null,
        IReadOnlyDictionary<string, string>? details = null,
        string? actor = null,
        CancellationToken cancellationToken = default,
        ISubmissionAuditStore? auditStoreOverride = null)
    {
        _rootActivity?.SetTag("outcome.status", outcomeStatus.ToString());
        _rootActivity?.SetTag("http.status", httpStatus);
        if (!string.IsNullOrWhiteSpace(errorCode))
        {
            _rootActivity?.SetTag("error.code", errorCode);
        }

        _instrumentation.RecordAuditAction(Action, outcomeStatus, httpStatus);

        var resolvedActor = !string.IsNullOrWhiteSpace(actor)
            ? actor
            : _actorContext?.IsAuthenticated == true
                ? _actorContext.AuditActorDisplay
                : null;

        var enrichedDetails = EnrichDetailsWithActor(details, _actorContext);

        await SubmissionAuditRecorder.SafeAppendAsync(
            auditStoreOverride ?? _auditStore,
            SubmissionId,
            Action,
            schemaName,
            schemaVersion,
            outcomeStatus,
            httpStatus,
            _processes.ToArray(),
            errorCode: errorCode,
            message: message,
            validationErrors: validationErrors,
            identifier: identifier,
            details: enrichedDetails,
            actor: resolvedActor,
            cancellationToken: cancellationToken);
    }

    public Task RecordErrorAuditAsync(
        string? schemaName,
        int? schemaVersion,
        Error error,
        SubmissionAuditOutcomeStatus? outcomeStatus = null,
        string? message = null,
        IReadOnlyList<ValidationError>? validationErrors = null,
        SubmissionAuditIdentifier? identifier = null,
        IReadOnlyDictionary<string, string>? details = null,
        string? actor = null,
        CancellationToken cancellationToken = default,
        ISubmissionAuditStore? auditStoreOverride = null)
    {
        var resolvedStatus = outcomeStatus ?? (error.Type is ErrorType.Validation or ErrorType.Forbidden or ErrorType.Conflict
            ? SubmissionAuditOutcomeStatus.Rejected
            : SubmissionAuditOutcomeStatus.Failed);

        _rootActivity?.SetStatus(ActivityStatusCode.Error, message ?? error.Description ?? error.Code);

        return RecordAuditAsync(
            schemaName,
            schemaVersion,
            resolvedStatus,
            SubmissionAuditRecorder.MapHttpStatus(error.Type),
            errorCode: error.Code,
            message: message ?? error.Description,
            validationErrors: validationErrors,
            identifier: identifier,
            details: details,
            actor: actor,
            cancellationToken: cancellationToken,
            auditStoreOverride: auditStoreOverride);
    }

    public void Dispose()
    {
        if (ReferenceEquals(CurrentScope.Value, this))
        {
            CurrentScope.Value = _previousScope;
        }

        _rootActivity?.Dispose();
    }

    private Activity? StartStepActivity(
        SubmissionProcessDescriptor descriptor,
        string? engineOverride,
        string? runtimeAddress = null)
    {
        var activity = EstateDataCollectionTelemetry.ApplicationActivitySource.StartActivity(descriptor.ProcessName);
        if (activity is not null)
        {
            activity.SetTag("process.name", descriptor.ProcessName);
            activity.SetTag("process.engine", engineOverride ?? descriptor.Engine);
            activity.SetTag("execution.trigger_kind", TriggerKind.ToString());

            if (!string.IsNullOrWhiteSpace(PipelineName))
            {
                activity.SetTag("workflow.pipeline", PipelineName);
            }

            if (!string.IsNullOrWhiteSpace(runtimeAddress))
            {
                activity.SetTag("workflow.step.address", runtimeAddress);
            }

            if (SubmissionId != Guid.Empty)
            {
                activity.SetTag("submission.id", SubmissionId.ToString());
            }

            foreach (var (key, value) in _context)
            {
                activity.SetTag(key, value);
            }
        }

        return activity;
    }

    private void RecordStep(
        SubmissionProcessDescriptor descriptor,
        ProcessStepDetails details,
        long durationMs,
        string? engineOverride,
        Activity? activity,
        string? errorCode,
        IReadOnlyList<SubmissionAuditValidationIssue>? errors,
        string? runtimeAddress = null)
    {
        var resolvedEngine = details.EngineOverride ?? engineOverride ?? descriptor.Engine;
        var execution = new SubmissionProcessExecution
        {
            ProcessName = descriptor.ProcessName,
            Engine = resolvedEngine,
            Outcome = details.Outcome,
            DurationMs = durationMs,
            ItemCount = details.ItemCount,
            Summary = details.Summary,
            ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? null : errorCode,
            Errors = errors is { Count: > 0 } ? errors : null,
            RuntimeAddress = string.IsNullOrWhiteSpace(runtimeAddress) ? null : runtimeAddress
        };

        _processes.Add(execution);
        _instrumentation.RecordProcess(FormatScopeContextLabel(), Action, PipelineName, TriggerKind, execution);

        if (activity is not null)
        {
            activity.SetTag("process.outcome", details.Outcome.ToString());
            if (details.ItemCount.HasValue)
            {
                activity.SetTag("process.item_count", details.ItemCount.Value);
            }

            if (!string.IsNullOrWhiteSpace(errorCode))
            {
                activity.SetTag("error.code", errorCode);
            }

            if (details.Outcome == SubmissionProcessOutcome.Failed)
            {
                activity.SetStatus(ActivityStatusCode.Error, details.Summary);
            }
        }
    }

    private string FormatScopeContextLabel()
    {
        if (SubmissionId != Guid.Empty)
        {
            return $"submission={SubmissionId}";
        }

        if (_context.Count > 0)
        {
            var parts = new List<string>(Math.Min(_context.Count, 3));
            foreach (var (key, value) in _context)
            {
                parts.Add($"{key}={value}");
                if (parts.Count == 3)
                {
                    break;
                }
            }

            return string.Join(", ", parts);
        }

        return $"execution={ExecutionId}";
    }

    private static IReadOnlyDictionary<string, string> MergeDetails(
        IReadOnlyDictionary<string, string>? existing,
        IReadOnlyDictionary<string, string> incoming)
    {
        if (existing is not { Count: > 0 })
        {
            return incoming;
        }

        var merged = new Dictionary<string, string>(existing, StringComparer.Ordinal);
        foreach (var (key, value) in incoming)
        {
            merged[key] = value;
        }

        return merged;
    }

    private static IReadOnlyDictionary<string, string>? EnrichDetailsWithActor(
        IReadOnlyDictionary<string, string>? existingDetails,
        IActorContext? actorContext)
    {
        if (actorContext is not { IsAuthenticated: true })
        {
            return existingDetails;
        }

        var merged = existingDetails is not null
            ? new Dictionary<string, string>(existingDetails, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

        merged.TryAdd("actor.authType", actorContext.AuthenticationType);

        if (!string.IsNullOrWhiteSpace(actorContext.ActorId))
        {
            merged.TryAdd("actor.id", actorContext.ActorId);
        }

        if (!string.IsNullOrWhiteSpace(actorContext.ActorName))
        {
            merged.TryAdd("actor.name", actorContext.ActorName);
        }

        if (!string.IsNullOrWhiteSpace(actorContext.SubscriptionId))
        {
            merged.TryAdd("actor.subscriptionId", actorContext.SubscriptionId);
        }

        if (!string.IsNullOrWhiteSpace(actorContext.SubscriptionName))
        {
            merged.TryAdd("actor.subscriptionName", actorContext.SubscriptionName);
        }

        foreach (var (key, value) in actorContext.Metadata)
        {
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
            {
                merged.TryAdd($"actor.meta.{key}", value);
            }
        }

        return merged;
    }

    private static IReadOnlyList<SubmissionAuditValidationIssue>? MapErrorToIssues(Error error)
    {
        if (error.ValidationErrors is { Count: > 0 } validationErrors)
        {
            return validationErrors
                .Select(e => new SubmissionAuditValidationIssue(e.PropertyPath, e.Message, e.RuleId, e.Severity))
                .ToArray();
        }

        var message = !string.IsNullOrWhiteSpace(error.Description) ? error.Description : error.Code;
        return string.IsNullOrWhiteSpace(message)
            ? null
            : [new SubmissionAuditValidationIssue(string.Empty, message, error.Code)];
    }
}
