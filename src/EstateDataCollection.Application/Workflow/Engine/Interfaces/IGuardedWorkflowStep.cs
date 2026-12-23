using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.Workflow.Engine.Interfaces;

/// <summary>
/// Opt-in security and actor-gating contract implemented by <see cref="WorkflowStepBase"/>.
/// Kept separate from <see cref="IWorkflowStep"/> so existing step mocks remain 100% compatible
/// while <c>WorkflowRunner</c> evaluates declarative actor requirements and async security guards
/// automatically during the <c>CanRun</c> gate.
/// </summary>
public interface IGuardedWorkflowStep
{
    /// <summary>
    /// Optional applicability filter: when non-empty and an authenticated actor is present whose
    /// <see cref="ActorType"/> is not in this set, <c>CanRun</c> returns <see cref="StepRunDecision.Disabled"/>
    /// (the step is skipped cleanly and the pipeline continues).
    /// </summary>
    IReadOnlySet<ActorType>? SupportedActorTypes { get; }

    /// <summary>
    /// Optional hard security requirement: caller must match one of these <see cref="ActorType"/> values
    /// or <c>WorkflowRunner</c> fails closed with <see cref="StepRunDecision.Deny"/>.
    /// Merged with any <see cref="RequireActorTypesAttribute"/> declared on the step class.
    /// </summary>
    IReadOnlySet<ActorType>? RequiredActorTypes { get; }

    /// <summary>
    /// Optional hard security requirement: caller's resolved <c>IActorPolicy</c> must match one of these types
    /// or <c>WorkflowRunner</c> fails closed with <see cref="StepRunDecision.Deny"/>.
    /// Merged with any <c>[RequireActorPolicies]</c> declared on the step class.
    /// </summary>
    IReadOnlyList<Type>? RequiredActorPolicies { get; }

    /// <summary>
    /// When <see langword="true"/>, automatically authorises the active
    /// <c>SubmissionSessionContextItem</c> via the caller's <c>IActorPolicy</c> before <c>ExecuteAsync</c>.
    /// </summary>
    bool RequiresSubmissionAuthorisation { get; }

    /// <summary>
    /// Optional async step-specific security guard hook evaluated during the <c>CanRun</c> gate
    /// after declarative actor and resource requirements pass.
    /// </summary>
    ValueTask<StepRunDecision> EvaluateSecurityAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default);
}
