using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Validators.Workflow;

/// <summary>
/// Standard base class for composable workflow steps.
/// Provides shared activation, operation-filter, dependency, and condition gating via <see cref="CanRun"/>
/// and standardised skip telemetry via <see cref="RecordSkipped"/>.
/// Workflow runners invoke <see cref="CanRun"/> before calling <see cref="ExecuteAsync"/>.
/// </summary>
public abstract class WorkflowStepBase : IWorkflowStep
{
    /// <summary>
    /// Canonical kebab-case address name for this step (e.g. "json-schema", "cross-submission-enrichment").
    /// </summary>
    public abstract string StepName { get; }

    public string StepId => StepName;

    /// <summary>
    /// Default activation state when neither instance options nor schema policy explicitly configure this step.
    /// Defaults to <c>false</c> (opt-in); core structural/quality steps override to <c>true</c>.
    /// </summary>
    public virtual bool DefaultEnabled => false;

    /// <summary>
    /// Optional set of operations supported by this step. Null permits all operations.
    /// </summary>
    public virtual IReadOnlySet<WorkflowOperationKind>? SupportedOperations => null;

    public abstract SubmissionProcessDescriptor ProcessDescriptor { get; }

    public abstract WorkflowEngineDescriptor EngineDescriptor { get; }

    public virtual StepRunDecision CanRun(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext)
    {
        if (!stepContext.Binding.Enabled)
        {
            return StepRunDecision.Disabled(
                WorkflowMessages.StepDisabledInPipelineBinding(stepContext.RuntimeAddress));
        }

        if (!stepContext.EffectiveEnabled)
        {
            return StepRunDecision.Disabled(
                WorkflowMessages.StepDisabledByPolicy(stepContext.RuntimeAddress));
        }

        if (!stepContext.IsOperationAllowed(context.OperationKind, SupportedOperations))
        {
            return StepRunDecision.Disabled(
                WorkflowMessages.StepNotEnabledForOperation(stepContext.RuntimeAddress, context.OperationKind));
        }

        if (stepContext.Binding.DependsOnSteps is { Count: > 0 })
        {
            foreach (var depStepId in stepContext.Binding.DependsOnSteps)
            {
                if (context.HasStepFailed(depStepId))
                {
                    var reason = string.Equals(depStepId, WorkflowStepIds.JsonSchema, StringComparison.OrdinalIgnoreCase)
                        ? WorkflowMessages.SkippedStructuralSchemaFailed
                        : WorkflowMessages.SkippedPrerequisiteStepFailed(depStepId);
                    return StepRunDecision.Skip(reason, recordTrace: true, countsAsFailure: true);
                }
            }
        }

        return stepContext.Binding.RunCondition switch
        {
            WorkflowStepCondition.NoCriticalIssues when context.HasCriticalIssues =>
                StepRunDecision.Skip(WorkflowMessages.SkippedCriticalIssue, recordTrace: true, countsAsFailure: true),
            WorkflowStepCondition.NoBlockingIssues when context.HasBlockingIssues =>
                StepRunDecision.Skip(WorkflowMessages.SkippedBlockingIssues, recordTrace: true, countsAsFailure: true),
            WorkflowStepCondition.PreviousStepSucceeded when !stepContext.PreviousStepSucceeded =>
                StepRunDecision.Skip(WorkflowMessages.SkippedPreviousStepFailed, recordTrace: true, countsAsFailure: true),
            _ => StepRunDecision.Allow()
        };
    }

    public abstract Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default);

    public virtual void RecordSkipped(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        string reason)
    {
        SubmissionExecutionScope.Current?.RecordSkipped(
            ProcessDescriptor,
            itemCount: 0,
            summary: reason);

        context.EngineTraces.Add(new ValidationEngineTrace(
            Descriptor: EngineDescriptor,
            Outcome: SubmissionProcessOutcome.Skipped,
            ItemsEvaluated: 0,
            ViolationCount: 0,
            DurationMs: 0,
            Summary: reason,
            RuntimeAddress: stepContext.RuntimeAddress));
    }
}
