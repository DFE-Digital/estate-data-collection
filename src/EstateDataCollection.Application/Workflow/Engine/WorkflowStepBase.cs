using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Engine;

/// <summary>
/// Standard base class for composable workflow steps.
/// Provides shared activation, operation-filter, dependency, and condition gating via <see cref="CanRun"/>
/// and standardised skip telemetry via <see cref="RecordSkipped"/>.
/// Workflow runners invoke <see cref="CanRun"/> before calling <see cref="ExecuteAsync"/>.
/// </summary>
public abstract class WorkflowStepBase : IWorkflowStep, IGuardedWorkflowStep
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
    /// Code-enforced governance restriction tier governing which layers may disable this step or narrow its
    /// allowed operations (ADR 0032). Defaults to <see cref="WorkflowStepGovernanceTier.SchemaConfigurable"/>.
    /// </summary>
    public virtual WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.SchemaConfigurable;

    /// <summary>
    /// Optional set of operations supported by this step. Null permits all operations.
    /// </summary>
    public virtual IReadOnlySet<WorkflowOperationKind>? SupportedOperations => null;

    /// <summary>
    /// Optional applicability filter restricting execution to specific <see cref="ActorType"/> callers.
    /// When an authenticated caller does not match, <see cref="CanRun"/> returns <see cref="StepRunDecision.Disabled"/>
    /// (skip cleanly, continue pipeline).
    /// </summary>
    public virtual IReadOnlySet<ActorType>? SupportedActorTypes => null;

    /// <summary>
    /// Optional hard security requirement: caller must match one of these <see cref="ActorType"/> values
    /// or <c>WorkflowRunner</c> fails closed with <see cref="StepRunDecision.Deny"/>.
    /// </summary>
    public virtual IReadOnlySet<ActorType>? RequiredActorTypes => null;

    /// <summary>
    /// Optional hard security requirement: caller's resolved <c>IActorPolicy</c> must match one of these types
    /// or <c>WorkflowRunner</c> fails closed with <see cref="StepRunDecision.Deny"/>.
    /// </summary>
    public virtual IReadOnlyList<Type>? RequiredActorPolicies => null;

    /// <summary>
    /// When <see langword="true"/>, automatically authorises <see cref="SubmissionSessionContextItem"/>
    /// via the caller's <c>IActorPolicy</c> during <c>WorkflowRunner</c>'s <c>CanRun</c> security gate.
    /// </summary>
    public virtual bool RequiresSubmissionAuthorisation => false;

    public abstract SubmissionProcessDescriptor ProcessDescriptor { get; }

    public abstract WorkflowEngineDescriptor EngineDescriptor { get; }

    public virtual StepRunDecision CanRun(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext)
    {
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

        if (SupportedActorTypes is { Count: > 0 } supportedActors &&
            context.TryGetItem<ActorContextItem>(out var actorItem) &&
            actorItem.Actor.IsAuthenticated &&
            !supportedActors.Contains(actorItem.Actor.ActorType))
        {
            return StepRunDecision.Disabled(
                $"Step '{stepContext.RuntimeAddress}' does not apply to actor type '{actorItem.Actor.ActorType}'.");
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

    public virtual ValueTask<StepRunDecision> EvaluateSecurityAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        return ValueTask.FromResult(StepRunDecision.Allow());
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
        ExecutionScope.Current?.RecordSkipped(
            ProcessDescriptor,
            itemCount: 0,
            summary: reason,
            runtimeAddress: stepContext.RuntimeAddress);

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
