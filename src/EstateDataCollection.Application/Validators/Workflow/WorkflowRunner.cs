using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Application.Validators.Workflow.Steps;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Validators.Workflow;

public sealed class WorkflowRunner : IWorkflowRunner
{
    private readonly Dictionary<string, IWorkflowStep> _stepsById;
    private readonly Dictionary<(WorkflowOperationKind OperationKind, string PipelineKey), WorkflowDefinition> _definitions;
    private readonly ProcessExecutionInstrumentation? _processInstrumentation;
    private readonly IReadOnlyList<WorkflowEngineDescriptor> _engineDescriptors;

    public WorkflowRunner(
        IEnumerable<IWorkflowStep> steps,
        IEnumerable<WorkflowDefinition>? definitions = null,
        ProcessExecutionInstrumentation? processInstrumentation = null)
    {
        _processInstrumentation = processInstrumentation;
        _stepsById = new Dictionary<string, IWorkflowStep>(StringComparer.OrdinalIgnoreCase);

        foreach (var step in steps)
        {
            _stepsById[step.StepId] = step;
        }

        _definitions = new Dictionary<(WorkflowOperationKind, string), WorkflowDefinition>();

        // Register built-in Default pipelines
        RegisterDefaultDefinitions();

        // Allow DI-registered definitions to override or extend defaults
        if (definitions is not null)
        {
            foreach (var def in definitions)
            {
                var key = string.IsNullOrWhiteSpace(def.PipelineKey)
                    ? WorkflowDefinition.DefaultPipelineKey
                    : def.PipelineKey.Trim();
                _definitions[(def.OperationKind, key)] = def;
            }
        }

        _engineDescriptors = BuildEngineDescriptors(_stepsById.Values);
    }

    public static WorkflowRunner CreateDefault(
        ISchemaValidator schemaValidator,
        IBusinessLogicValidator logicValidator,
        ProcessExecutionInstrumentation? processInstrumentation = null,
        IIdentifierIndexRepository? identifierIndexRepository = null,
        IReferenceDataProvider? referenceDataProvider = null,
        Abstraction.Cde.ICdeViewProvider? cdeViewProvider = null)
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
            steps.Add(new CdeViewEnrichmentWorkflowStep(cdeViewProvider));
        }

        steps.Add(new QualityRulesWorkflowStep(logicValidator));

        return new WorkflowRunner(steps, definitions: null, processInstrumentation);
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
        return _definitions.Values
            .OrderBy(d => d.PipelineKey, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.OperationKind)
            .ToArray();
    }

    public async Task<Result<PayloadValidationReport>> RunAsync(
        WorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        var pipelineKey = string.IsNullOrWhiteSpace(context.PipelineKey)
            ? WorkflowDefinition.DefaultPipelineKey
            : context.PipelineKey.Trim();

        if (!_definitions.TryGetValue((context.OperationKind, pipelineKey), out var definition))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed.GetName(),
                WorkflowMessages.WorkflowPipelineNotRegistered(pipelineKey, context.OperationKind));
        }

        var ambientScope = SubmissionExecutionScope.Current;
        using var ownedScope = ambientScope is null
            ? SubmissionExecutionScope.Start(
                context.IsDraftUpdate ? "ValidateDraftPayload" : "ValidatePayload",
                submissionId: context.SubmissionId ?? Guid.Empty,
                instrumentation: _processInstrumentation,
                initialCapacity: definition.Steps.Count)
            : null;
        var scope = ambientScope ?? ownedScope!;

        var previousStepSucceeded = true;

        foreach (var binding in definition.Steps)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!binding.Enabled)
            {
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
                context.Options);

            var stepContext = new WorkflowStepExecutionContext(
                Address: new WorkflowStepAddress(definition.PipelineKey, step.StepId),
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
                continue;
            }

            var stepResult = await step.ExecuteAsync(context, stepContext, cancellationToken);
            if (stepResult.IsFailure)
            {
                return stepResult.Error;
            }

            var outcome = stepResult.Value;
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

        return context.BuildReport(scope.Processes.ToArray());
    }

    private void RegisterDefaultDefinitions()
    {
        _definitions[(WorkflowOperationKind.SubmissionDraft, WorkflowDefinition.DefaultPipelineKey)] =
            new WorkflowDefinition(
                WorkflowOperationKind.SubmissionDraft,
                WorkflowDefinition.DefaultPipelineKey,
                WorkflowDefinition.DefaultSubmissionSteps);

        _definitions[(WorkflowOperationKind.SubmissionFinalise, WorkflowDefinition.DefaultPipelineKey)] =
            new WorkflowDefinition(
                WorkflowOperationKind.SubmissionFinalise,
                WorkflowDefinition.DefaultPipelineKey,
                WorkflowDefinition.DefaultSubmissionSteps);

        _definitions[(WorkflowOperationKind.SchemaVerify, WorkflowDefinition.DefaultPipelineKey)] =
            new WorkflowDefinition(
                WorkflowOperationKind.SchemaVerify,
                WorkflowDefinition.DefaultPipelineKey,
                WorkflowDefinition.DefaultSubmissionSteps);

        _definitions[(WorkflowOperationKind.SchemaIngest, WorkflowDefinition.DefaultPipelineKey)] =
            new WorkflowDefinition(
                WorkflowOperationKind.SchemaIngest,
                WorkflowDefinition.DefaultPipelineKey,
                WorkflowDefinition.DefaultSubmissionSteps);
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
