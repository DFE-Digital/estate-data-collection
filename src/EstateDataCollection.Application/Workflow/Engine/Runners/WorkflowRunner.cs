using System.Diagnostics;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Resolvers;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Engine.Runners;

public sealed class WorkflowRunner : IWorkflowRunner
{
    private readonly Dictionary<string, IWorkflowStep> _stepsById;
    private readonly IPipelineRegistry _registry;
    private readonly ProcessExecutionInstrumentation _processInstrumentation;
    private readonly IWorkflowSecurityEvaluator _securityEvaluator;
    private readonly IReadOnlyList<WorkflowEngineDescriptor> _engineDescriptors;

    public WorkflowRunner(
        IEnumerable<IWorkflowStep> steps,
        IPipelineRegistry registry,
        ProcessExecutionInstrumentation processInstrumentation,
        IWorkflowSecurityEvaluator? securityEvaluator = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(processInstrumentation);

        _registry = registry;
        _processInstrumentation = processInstrumentation;
        _securityEvaluator = securityEvaluator ?? new WorkflowSecurityEvaluator();
        _stepsById = new Dictionary<string, IWorkflowStep>(StringComparer.OrdinalIgnoreCase);

        foreach (var step in steps)
        {
            _stepsById[step.StepId] = step;
        }

        _engineDescriptors = BuildEngineDescriptors(_stepsById.Values);
    }

    public IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredEngineDescriptors()
    {
        return _engineDescriptors;
    }

    public IReadOnlyList<IWorkflowStep> GetRegisteredSteps()
    {
        return _stepsById.Values.ToArray();
    }

    public IReadOnlyList<WorkflowDefinition> GetRegisteredDefinitions()
    {
        return _registry.GetAll();
    }

    public async Task<Result<PayloadValidationReport>> RunAsync(
        WorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        var execution = await ExecuteAsync(context, startAtStepId: null, cancellationToken);
        return UnwrapPayloadReport(execution);
    }

    public async Task<Result<PayloadValidationReport>> RunAsync(
        WorkflowDefinition definition,
        WorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        var execution = await ExecuteAsync(definition, context, startAtStepId: null, cancellationToken);
        return UnwrapPayloadReport(execution);
    }

    public Task<Result<WorkflowExecutionResult>> ExecuteAsync(
        WorkflowContext context,
        string? startAtStepId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.TryGetItem<NullPipelineContextItem>(out _) || string.IsNullOrWhiteSpace(context.PipelineName))
        {
            return Task.FromResult(Result<WorkflowExecutionResult>.Failure(
                Error.Validation(
                    ErrorCodes.SchemaVerificationFailed.GetName(),
                    WorkflowMessages.WorkflowPipelineNotSpecified)));
        }

        var definition = _registry.GetByName(context.PipelineName);
        if (definition is null)
        {
            return Task.FromResult(Result<WorkflowExecutionResult>.Failure(
                Error.Validation(
                    ErrorCodes.SchemaVerificationFailed.GetName(),
                    WorkflowMessages.WorkflowPipelineNotRegistered(context.PipelineName))));
        }

        return ExecuteAsync(definition, context, startAtStepId, cancellationToken);
    }

    public async Task<Result<WorkflowExecutionResult>> ExecuteAsync(
        WorkflowDefinition definition,
        WorkflowContext context,
        string? startAtStepId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(context);

        var trimmedStartStepId = string.IsNullOrWhiteSpace(startAtStepId) ? null : startAtStepId.Trim();
        var startIndex = 0;
        if (trimmedStartStepId is not null)
        {
            startIndex = -1;
            for (var i = 0; i < definition.Steps.Count; i++)
            {
                if (string.Equals(definition.Steps[i].StepId, trimmedStartStepId, StringComparison.OrdinalIgnoreCase))
                {
                    startIndex = i;
                    break;
                }
            }

            if (startIndex < 0)
            {
                return Error.Validation(
                    ErrorCodes.WorkflowStepNotFoundInPipeline,
                    new { Message = WorkflowMessages.StepNotFoundForResume(definition.Name, trimmedStartStepId) });
            }
        }

        context.MarkStarted(Stopwatch.GetTimestamp());

        try
        {
            var triggerKind = context.OperationKind == WorkflowOperationKind.SchemaVerify
                ? ExecutionTriggerKind.Verification
                : ExecutionTriggerKind.Pipeline;

            var ambientScope = ExecutionScope.Current;
            using var ownedScope = ambientScope is null
                ? ExecutionScope.Start(
                    action: definition.Name,
                    submissionId: context.SubmissionId ?? Guid.Empty,
                    instrumentation: _processInstrumentation,
                    initialCapacity: definition.Steps.Count,
                    triggerKind: triggerKind,
                    pipelineName: definition.Name,
                    context: context.ScopeContext)
                : null;
            var scope = ambientScope ?? ownedScope!;
            scope.SetPipeline(definition.Name);
            if (context.ScopeContext is { Count: > 0 })
            {
                scope.SetContext(context.ScopeContext);
            }

            var processCountBefore = scope.Processes.Count;
            var previousStepSucceeded = true;
            var stepsExecuted = 0;
            var stepsSkipped = 0;
            IWorkflowInfoState? terminalState = null;

            var pipelineSecurityDecision = await _securityEvaluator.EvaluatePipelineAsync(
                definition,
                context,
                cancellationToken);
            if (pipelineSecurityDecision.IsDenied)
            {
                var deniedError = pipelineSecurityDecision.DenialError
                                  ?? Error.Forbidden(ErrorCodes.ActorPolicyNotPermitted);
                var deniedSummary = pipelineSecurityDecision.SkipReason ?? deniedError.Description ?? deniedError.Code;
                scope.SetAuditOutcome(
                    outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
                    httpStatus: 403,
                    message: deniedSummary);
                terminalState = new WorkflowFailedInfo(
                    FailedAtUtc: DateTimeOffset.UtcNow,
                    Error: deniedError,
                    FailedStepId: definition.Name,
                    RuntimeAddress: definition.Name,
                    IsTransient: false,
                    Summary: deniedSummary);
            }

            for (var i = 0; terminalState is null && i < definition.Steps.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var binding = definition.Steps[i];

                if (i < startIndex)
                {
                    var skippedAddress = new WorkflowStepAddress(definition.Name, binding.StepId).ToString();
                    var skipReason = WorkflowMessages.StepSkippedResumedFromBookmark(skippedAddress, trimmedStartStepId!);
                    context.StepOutcomes[binding.StepId] = new WorkflowStepOutcome(
                        Succeeded: true,
                        Summary: skipReason,
                        WasSkipped: true);
                    stepsSkipped++;
                    continue;
                }

                var hasRegisteredStep = _stepsById.TryGetValue(binding.StepId, out var step);
                var isSecurityInvariant = hasRegisteredStep && step!.GovernanceTier == WorkflowStepGovernanceTier.SecurityInvariant;

                if (!binding.Enabled && !isSecurityInvariant)
                {
                    var disabledAddress = new WorkflowStepAddress(definition.Name, binding.StepId).ToString();
                    context.StepOutcomes[binding.StepId] = new WorkflowStepOutcome(
                        Succeeded: true,
                        Summary: WorkflowMessages.StepDisabledInPipelineBinding(disabledAddress),
                        WasSkipped: true);
                    stepsSkipped++;
                    continue;
                }

                if (!hasRegisteredStep || step is null)
                {
                    if (!binding.Required)
                    {
                        stepsSkipped++;
                        continue;
                    }

                    var missingStepError = Error.Failure(
                        ErrorCodes.SchemaVerificationFailed.GetName(),
                        WorkflowMessages.RequiredWorkflowStepNotRegistered(binding.StepId));
                    var processesOnMissing = SliceProcesses(scope, processCountBefore);
                    context.MarkCompleted();
                    return context.BuildExecutionResult(
                        new WorkflowFailedInfo(
                            FailedAtUtc: DateTimeOffset.UtcNow,
                            Error: missingStepError,
                            FailedStepId: binding.StepId,
                            RuntimeAddress: new WorkflowStepAddress(definition.Name, binding.StepId).ToString(),
                            IsTransient: false,
                            Summary: missingStepError.Description),
                        processesOnMissing,
                        definition.ErrorPolicy,
                        pipelineNameOverride: definition.Name);
                }

                context.Policy.TryGetStepPolicy(step.StepId, out var schemaStepPolicy);
                var effectiveFilePolicy = context.TryGetItem<SchemaContextItem>(out var schemaCtxItem)
                    ? schemaCtxItem?.FilePolicy
                    : null;
                var activation = WorkflowStepActivationResolver.ResolveStepActivation(
                    step.StepId,
                    step.DefaultEnabled,
                    context.Policy,
                    context.Options,
                    context.GroupProfile,
                    step.GovernanceTier,
                    effectiveFilePolicy);

                var allowSchemaOperationNarrowing = WorkflowStepActivationResolver.CanSchemaRestrictOperations(
                    step.GovernanceTier,
                    context.GroupProfile);

                if (activation.GovernanceOverrideBlocked)
                {
                    scope.SetContext($"workflow.governance_blocked.{step.StepId}", "disable");
                }

                if (!allowSchemaOperationNarrowing && schemaStepPolicy?.Operations is { Count: > 0 })
                {
                    scope.SetContext($"workflow.governance_blocked.{step.StepId}", "operations");
                }

                var stepContext = new WorkflowStepExecutionContext(
                    Address: new WorkflowStepAddress(definition.Name, step.StepId),
                    Binding: binding,
                    SchemaStepPolicy: schemaStepPolicy,
                    EffectiveEnabled: activation.Enabled,
                    PreviousStepSucceeded: previousStepSucceeded,
                    AllowSchemaOperationNarrowing: allowSchemaOperationNarrowing);

                var runDecision = step.CanRun(context, stepContext);
                if (runDecision.Allowed)
                {
                    runDecision = await _securityEvaluator.EvaluateStepAsync(
                        step,
                        context,
                        stepContext,
                        cancellationToken);
                }

                if (runDecision.IsDenied)
                {
                    var deniedError = runDecision.DenialError
                                      ?? Error.Forbidden(ErrorCodes.ActorPolicyNotPermitted);
                    var deniedSummary = string.IsNullOrWhiteSpace(runDecision.SkipReason)
                        ? deniedError.Description ?? deniedError.Code
                        : runDecision.SkipReason;

                    scope.SetAuditOutcome(
                        outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
                        httpStatus: 403,
                        message: deniedSummary);

                    context.StepOutcomes[step.StepId] = new WorkflowStepOutcome(
                        Succeeded: false,
                        Summary: deniedSummary,
                        TraceOutcome: SubmissionProcessOutcome.Failed,
                        ViolationCount: 1);

                    context.EngineTraces.Add(new ValidationEngineTrace(
                        Descriptor: step.EngineDescriptor,
                        Outcome: SubmissionProcessOutcome.Failed,
                        ItemsEvaluated: 0,
                        ViolationCount: 1,
                        DurationMs: 0,
                        Summary: deniedSummary,
                        RuntimeAddress: stepContext.RuntimeAddress));

                    terminalState = new WorkflowFailedInfo(
                        FailedAtUtc: DateTimeOffset.UtcNow,
                        Error: deniedError,
                        FailedStepId: step.StepId,
                        RuntimeAddress: stepContext.RuntimeAddress,
                        IsTransient: false,
                        Summary: deniedSummary);
                    break;
                }

                if (!runDecision.Allowed)
                {
                    var skipReason = string.IsNullOrWhiteSpace(runDecision.SkipReason)
                        ? WorkflowMessages.StepSkippedDefault(stepContext.RuntimeAddress)
                        : runDecision.SkipReason;

                    if (runDecision.RecordTrace)
                    {
                        step.RecordSkipped(context, stepContext, skipReason);
                    }

                    context.StepOutcomes[step.StepId] = new WorkflowStepOutcome(
                        Succeeded: !runDecision.CountsAsFailure,
                        Summary: skipReason,
                        WasSkipped: true);
                    stepsSkipped++;

                    if (runDecision.CountsAsFailure)
                    {
                        previousStepSucceeded = false;
                    }

                    continue;
                }

                stepContext = stepContext with { StartedTimestamp = Stopwatch.GetTimestamp() };
                var traceCountBefore = context.EngineTraces.Count;
                Result<WorkflowStepOutcome> stepResult;

                try
                {
                    stepResult = await step.ExecuteAsync(context, stepContext, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var failedElapsed = stepContext.Elapsed;
                    context.StepDurations[step.StepId] = failedElapsed;
                    context.StepOutcomes[step.StepId] = new WorkflowStepOutcome(
                        Succeeded: false,
                        Summary: ex.Message,
                        TraceOutcome: SubmissionProcessOutcome.Failed,
                        ViolationCount: 1);

                    if (context.EngineTraces.Count == traceCountBefore)
                    {
                        context.EngineTraces.Add(new ValidationEngineTrace(
                            Descriptor: step.EngineDescriptor,
                            Outcome: SubmissionProcessOutcome.Failed,
                            ItemsEvaluated: 0,
                            ViolationCount: 1,
                            DurationMs: (long)failedElapsed.TotalMilliseconds,
                            Summary: ex.Message,
                            RuntimeAddress: stepContext.RuntimeAddress));
                    }

                    throw;
                }

                var elapsed = stepContext.Elapsed;
                var durationMs = (long)elapsed.TotalMilliseconds;
                context.StepDurations[step.StepId] = elapsed;

                if (stepResult.IsFailure)
                {
                    var failureSummary = stepResult.Error.Description ?? stepResult.Error.Code;
                    context.StepOutcomes[step.StepId] = new WorkflowStepOutcome(
                        Succeeded: false,
                        Summary: failureSummary,
                        TraceOutcome: SubmissionProcessOutcome.Failed,
                        ViolationCount: 1);

                    if (context.EngineTraces.Count == traceCountBefore)
                    {
                        context.EngineTraces.Add(new ValidationEngineTrace(
                            Descriptor: step.EngineDescriptor,
                            Outcome: SubmissionProcessOutcome.Failed,
                            ItemsEvaluated: 0,
                            ViolationCount: 1,
                            DurationMs: durationMs,
                            Summary: failureSummary,
                            RuntimeAddress: stepContext.RuntimeAddress));
                    }

                    terminalState = new WorkflowFailedInfo(
                        FailedAtUtc: DateTimeOffset.UtcNow,
                        Error: stepResult.Error,
                        FailedStepId: step.StepId,
                        RuntimeAddress: stepContext.RuntimeAddress,
                        IsTransient: IsLikelyTransientError(stepResult.Error),
                        Summary: failureSummary);
                    break;
                }

                var outcome = stepResult.Value;
                if (outcome.WasSkipped)
                {
                    stepsSkipped++;
                }
                else
                {
                    stepsExecuted++;
                }

                if (outcome.Suspension is { } suspension)
                {
                    var suspendedSummary = outcome.TraceSummary
                        ?? outcome.Summary
                        ?? WorkflowMessages.StepSuspendedAwaitingExternal(suspension.WaitingForEvent, suspension.CorrelationKey);

                    scope.RecordAwaitingExternal(
                        step.ProcessDescriptor,
                        suspension.WaitingForEvent,
                        suspension.CorrelationKey,
                        durationMs: durationMs,
                        summary: suspendedSummary,
                        runtimeAddress: stepContext.RuntimeAddress);

                    if (!outcome.SuppressRunnerTrace && context.EngineTraces.Count == traceCountBefore)
                    {
                        context.EngineTraces.Add(new ValidationEngineTrace(
                            Descriptor: step.EngineDescriptor,
                            Outcome: SubmissionProcessOutcome.AwaitingExternal,
                            ItemsEvaluated: outcome.ItemsEvaluated,
                            ViolationCount: 0,
                            DurationMs: durationMs,
                            Summary: suspendedSummary,
                            RuntimeAddress: stepContext.RuntimeAddress));
                    }

                    context.StepOutcomes[step.StepId] = outcome;
                    terminalState = new WorkflowSuspendedInfo(
                        SuspendedAtUtc: DateTimeOffset.UtcNow,
                        WaitingForEvent: suspension.WaitingForEvent,
                        CorrelationKey: suspension.CorrelationKey,
                        SuspendedStepId: step.StepId,
                        RuntimeAddress: stepContext.RuntimeAddress,
                        ResumeAtStepId: suspension.ResumeAtStepId,
                        EntityType: suspension.EntityType,
                        EntityRef: suspension.EntityRef,
                        ExpiresAtUtc: suspension.ExpiresAtUtc,
                        Reason: suspension.Reason,
                        Summary: suspendedSummary);
                    break;
                }

                if (!outcome.SuppressRunnerTrace && context.EngineTraces.Count == traceCountBefore)
                {
                    var traceOutcome = outcome.TraceOutcome ?? (outcome.WasSkipped
                        ? SubmissionProcessOutcome.Skipped
                        : outcome.Succeeded
                            ? SubmissionProcessOutcome.Succeeded
                            : SubmissionProcessOutcome.ValidationErrorsFound);

                    context.EngineTraces.Add(new ValidationEngineTrace(
                        Descriptor: step.EngineDescriptor,
                        Outcome: traceOutcome,
                        ItemsEvaluated: outcome.ItemsEvaluated,
                        ViolationCount: outcome.ViolationCount,
                        DurationMs: durationMs,
                        Summary: outcome.TraceSummary ?? outcome.Summary,
                        RuntimeAddress: stepContext.RuntimeAddress));
                }

                context.StepOutcomes[step.StepId] = outcome;
                if (!outcome.WasSkipped)
                {
                    previousStepSucceeded = outcome.Succeeded;
                }

                if (outcome.HaltPipeline)
                {
                    break;
                }
            }

            context.MarkCompleted();
            var processesExecuted = SliceProcesses(scope, processCountBefore);
            terminalState ??= new WorkflowCompletedInfo(
                CompletedAtUtc: DateTimeOffset.UtcNow,
                Duration: context.Elapsed,
                HasBlockingIssues: context.HasBlockingIssues,
                StepsExecuted: stepsExecuted,
                StepsSkipped: stepsSkipped,
                Summary: context.HasBlockingIssues
                    ? $"Completed with blocking validation issue(s) ({stepsExecuted} executed, {stepsSkipped} skipped)."
                    : $"Completed ({stepsExecuted} executed, {stepsSkipped} skipped).");

            return context.BuildExecutionResult(
                terminalState,
                processesExecuted,
                definition.ErrorPolicy,
                pipelineNameOverride: definition.Name);
        }
        finally
        {
            context.MarkCompleted();
        }
    }

    private static Result<PayloadValidationReport> UnwrapPayloadReport(Result<WorkflowExecutionResult> execution)
    {
        if (execution.IsFailure)
        {
            return execution.Error;
        }

        if (execution.Value.State is WorkflowFailedInfo failed)
        {
            return failed.Error;
        }

        return execution.Value.ToPayloadValidationReport();
    }

    private static SubmissionProcessExecution[] SliceProcesses(ExecutionScope scope, int processCountBefore)
    {
        return scope.Processes.Count > processCountBefore
            ? scope.Processes.Skip(processCountBefore).ToArray()
            : [];
    }

    private static bool IsLikelyTransientError(Error error)
    {
        return error.Type == ErrorType.Unexpected ||
               string.Equals(error.Code, ErrorCodes.StorageUploadFailed.GetName(), StringComparison.OrdinalIgnoreCase) ||
               string.Equals(error.Code, ErrorCodes.StorageReadFailed.GetName(), StringComparison.OrdinalIgnoreCase) ||
               string.Equals(error.Code, ErrorCodes.WorkflowBookmarkConflict.GetName(), StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<WorkflowEngineDescriptor> BuildEngineDescriptors(IEnumerable<IWorkflowStep> steps)
    {
        var list = new List<WorkflowEngineDescriptor>();
        foreach (var step in steps)
        {
            if (string.Equals(step.StepId, WorkflowStepIds.QualityRules, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            list.Add(step.EngineDescriptor);
        }

        return list;
    }
}
