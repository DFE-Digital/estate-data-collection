using System.Diagnostics;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Resolvers;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Workflow.Engine.Runners;

public sealed class WorkflowRunner : IWorkflowRunner
{
    private readonly Dictionary<string, IWorkflowStep> _stepsById;
    private readonly IPipelineRegistry _registry;
    private readonly ProcessExecutionInstrumentation _processInstrumentation;
    private readonly IReadOnlyList<WorkflowEngineDescriptor> _engineDescriptors;

    public WorkflowRunner(
        IEnumerable<IWorkflowStep> steps,
        IPipelineRegistry registry,
        ProcessExecutionInstrumentation processInstrumentation)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(processInstrumentation);

        _registry = registry;
        _processInstrumentation = processInstrumentation;
        _stepsById = new Dictionary<string, IWorkflowStep>(StringComparer.OrdinalIgnoreCase);

        foreach (var step in steps)
        {
            _stepsById[step.StepId] = step;
        }

        _engineDescriptors = BuildEngineDescriptors(_stepsById.Values);
    }

    public static WorkflowRunner CreateDefault(
        ISchemaValidator schemaValidator,
        IBusinessLogicValidator logicValidator,
        ProcessExecutionInstrumentation? processInstrumentation = null,
        IIdentifierIndexRepository? identifierIndexRepository = null,
        IReferenceDataProvider? referenceDataProvider = null,
        Abstraction.Cde.ICdeViewProvider? cdeViewProvider = null,
        IEnumerable<WorkflowDefinition>? additionalDefinitions = null)
    {
        var steps = new List<IWorkflowStep>
        {
            new JsonSchemaWorkflowStep(schemaValidator),
            new IdentifierExtractionWorkflowStep(),
            new PayloadEntityEnrichmentWorkflowStep()
        };

        if (identifierIndexRepository is not null)
        {
            steps.Add(new CrossSubmissionEnrichmentWorkflowStep(identifierIndexRepository));
        }

        if (referenceDataProvider is not null)
        {
            steps.Add(new ReferenceDataEnrichmentWorkflowStep(referenceDataProvider));
        }

        if (cdeViewProvider is not null)
        {
            steps.Add(new CdeViewEnrichmentWorkflowStep(
                cdeViewProvider,
                Options.Create(new CdeViewOptions()),
                new CdeViewEnrichmentInstrumentation(NullLogger<CdeViewEnrichmentWorkflowStep>.Instance)));
        }

        steps.Add(new QualityRulesWorkflowStep(logicValidator));

        return new WorkflowRunner(
            steps,
            PipelineRegistry.CreateDefault(additionalDefinitions),
            processInstrumentation ?? new ProcessExecutionInstrumentation(NullLogger<ProcessExecutionInstrumentation>.Instance));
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

    public Task<Result<PayloadValidationReport>> RunAsync(
        WorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var definition = _registry.GetByName(context.PipelineName);
        if (definition is null)
        {
            return Task.FromResult(Result<PayloadValidationReport>.Failure(
                Error.Validation(
                    ErrorCodes.SchemaVerificationFailed.GetName(),
                    WorkflowMessages.WorkflowPipelineNotRegistered(context.PipelineName))));
        }

        return RunAsync(definition, context, cancellationToken);
    }

    public async Task<Result<PayloadValidationReport>> RunAsync(
        WorkflowDefinition definition,
        WorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(context);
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

            foreach (var binding in definition.Steps)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!binding.Enabled)
                {
                    var disabledAddress = new WorkflowStepAddress(definition.Name, binding.StepId).ToString();
                    context.StepOutcomes[binding.StepId] = new WorkflowStepOutcome(
                        Succeeded: true,
                        Summary: WorkflowMessages.StepDisabledInPipelineBinding(disabledAddress),
                        WasSkipped: true);
                    continue;
                }

                if (!_stepsById.TryGetValue(binding.StepId, out var step))
                {
                    if (!binding.Required)
                    {
                        continue;
                    }

                    return Error.Failure(
                        ErrorCodes.SchemaVerificationFailed.GetName(),
                        WorkflowMessages.RequiredWorkflowStepNotRegistered(binding.StepId));
                }

                context.Policy.TryGetStepPolicy(step.StepId, out var schemaStepPolicy);
                var effectiveEnabled = WorkflowStepActivationResolver.IsStepEnabled(
                    step.StepId,
                    step.DefaultEnabled,
                    context.Policy,
                    context.Options,
                    context.GroupProfile);

                var stepContext = new WorkflowStepExecutionContext(
                    Address: new WorkflowStepAddress(definition.Name, step.StepId),
                    Binding: binding,
                    SchemaStepPolicy: schemaStepPolicy,
                    EffectiveEnabled: effectiveEnabled,
                    PreviousStepSucceeded: previousStepSucceeded);

                var runDecision = step.CanRun(context, stepContext);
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

                    return stepResult.Error;
                }

                var outcome = stepResult.Value;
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

            var processesExecuted = scope.Processes.Count > processCountBefore
                ? scope.Processes.Skip(processCountBefore).ToArray()
                : [];
            return context.BuildReport(processesExecuted, definition.ErrorPolicy);
        }
        finally
        {
            context.MarkCompleted();
        }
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
