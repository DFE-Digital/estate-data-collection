using System.Collections.Concurrent;
using System.Reflection;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Application.Security.Requirements;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.Workflow.Engine.Resolvers;

/// <summary>
/// Default <see cref="IWorkflowSecurityEvaluator"/> enforcing pipeline-level and step-level
/// <c>[RequireActorTypes]</c>, <c>[RequireActorPolicies]</c>, <see cref="IGuardedWorkflowStep.RequiresSubmissionAuthorisation"/>,
/// and <see cref="IGuardedWorkflowStep.EvaluateSecurityAsync"/> during <c>WorkflowRunner</c>'s <c>CanRun</c> gate.
/// </summary>
public sealed class WorkflowSecurityEvaluator(
    IActorPolicyResolver? policyResolver = null
) : IWorkflowSecurityEvaluator
{
    private static readonly ConcurrentDictionary<Type, ActorPolicyRequirement> AttributeRequirementCache = new();

    public async ValueTask<StepRunDecision> EvaluatePipelineAsync(
        WorkflowDefinition definition,
        WorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(context);

        var hasPipelineActorTypes = definition.RequiredActorTypes is { Count: > 0 };
        var hasPipelinePolicies = definition.RequiredActorPolicies is { Count: > 0 };
        if (!hasPipelineActorTypes && !hasPipelinePolicies)
        {
            return StepRunDecision.Allow();
        }

        var requirement = new ActorPolicyRequirement(
            policyTypeRequirements: hasPipelinePolicies ? [definition.RequiredActorPolicies!] : null,
            actorTypeRequirements: hasPipelineActorTypes ? [definition.RequiredActorTypes!] : null);

        return await EvaluateRequirementAsync(requirement, context, cancellationToken);
    }

    public async ValueTask<StepRunDecision> EvaluateStepAsync(
        IWorkflowStep step,
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(stepContext);

        var guarded = step as IGuardedWorkflowStep;
        var requirement = BuildStepRequirement(step.GetType(), guarded);

        if (requirement.HasConstraints)
        {
            var reqDecision = await EvaluateRequirementAsync(requirement, context, cancellationToken);
            if (!reqDecision.Allowed)
            {
                return reqDecision;
            }
        }

        if (guarded?.RequiresSubmissionAuthorisation == true &&
            context.TryGetItem<SubmissionSessionContextItem>(out var sessionItem))
        {
            if (context.TryGetItem<ActorContextItem>(out var actorItem))
            {
                var actor = actorItem.Actor;
                if (!actor.IsAuthenticated)
                {
                    if (!string.IsNullOrWhiteSpace(sessionItem.Session.OwnerOrgKey))
                    {
                        return StepRunDecision.Deny(Error.Forbidden(ErrorCodes.SubmissionAccessDenied));
                    }
                }
                else
                {
                    var policy = ResolveEffectivePolicy(actorItem);
                    var resource = new SecurityResource(
                        OwnerOrgKey: sessionItem.Session.OwnerOrgKey,
                        ContractGroup: sessionItem.Session.SchemaGroup,
                        Entity: sessionItem.Session);
                    var authResult = await policy.AuthoriseAsync(actor, resource, cancellationToken);
                    if (authResult.IsFailure)
                    {
                        return StepRunDecision.Deny(authResult.Error);
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(sessionItem.Session.OwnerOrgKey))
            {
                return StepRunDecision.Deny(Error.Forbidden(ErrorCodes.SubmissionAccessDenied));
            }
        }

        if (guarded is not null)
        {
            return await guarded.EvaluateSecurityAsync(context, stepContext, cancellationToken);
        }

        return StepRunDecision.Allow();
    }

    private async ValueTask<StepRunDecision> EvaluateRequirementAsync(
        ActorPolicyRequirement requirement,
        WorkflowContext context,
        CancellationToken cancellationToken)
    {
        if (!context.TryGetItem<ActorContextItem>(out var actorItem) || !actorItem.Actor.IsAuthenticated)
        {
            return StepRunDecision.Deny(Error.Forbidden(ErrorCodes.ActorPolicyNotPermitted));
        }

        var policy = ResolveEffectivePolicy(actorItem);
        var baseline = await policy.CanAccessAsync(actorItem.Actor, cancellationToken);
        if (baseline.IsFailure)
        {
            return StepRunDecision.Deny(baseline.Error);
        }

        var eval = requirement.Evaluate(policy);
        return eval.IsFailure
            ? StepRunDecision.Deny(eval.Error)
            : StepRunDecision.Allow();
    }

    private IActorPolicy ResolveEffectivePolicy(ActorContextItem actorItem)
    {
        if (actorItem.Policy is not null)
        {
            return actorItem.Policy;
        }

        return policyResolver is not null
            ? policyResolver.Resolve(actorItem.Actor)
            : Security.Policies.NullActorPolicy.Instance;
    }

    private static ActorPolicyRequirement BuildStepRequirement(Type stepType, IGuardedWorkflowStep? guarded)
    {
        var attrReq = AttributeRequirementCache.GetOrAdd(stepType, ExtractAttributeRequirement);
        var hasPropPolicies = guarded?.RequiredActorPolicies is { Count: > 0 };
        var hasPropTypes = guarded?.RequiredActorTypes is { Count: > 0 };

        if (!hasPropPolicies && !hasPropTypes)
        {
            return attrReq;
        }

        var policyGroups = new List<IReadOnlyList<Type>>(attrReq.PolicyTypeRequirements);
        var typeGroups = new List<IReadOnlyList<ActorType>>(attrReq.ActorTypeRequirements);

        if (hasPropPolicies)
        {
            policyGroups.Add(guarded!.RequiredActorPolicies!);
        }

        if (hasPropTypes)
        {
            typeGroups.Add(guarded!.RequiredActorTypes!.ToArray());
        }

        return new ActorPolicyRequirement(policyGroups, typeGroups);
    }

    private static ActorPolicyRequirement ExtractAttributeRequirement(Type stepType)
    {
        var policyGroups = new List<IReadOnlyList<Type>>();
        var typeGroups = new List<IReadOnlyList<ActorType>>();

        foreach (var attr in stepType.GetCustomAttributes<RequireActorPoliciesAttribute>(inherit: true))
        {
            if (attr.PolicyTypes.Count > 0)
            {
                policyGroups.Add(attr.PolicyTypes);
            }
        }

        foreach (var attr in stepType.GetCustomAttributes<RequireActorTypesAttribute>(inherit: true))
        {
            if (attr.ActorTypes.Count > 0)
            {
                typeGroups.Add(attr.ActorTypes);
            }
        }

        return policyGroups.Count == 0 && typeGroups.Count == 0
            ? ActorPolicyRequirement.Empty
            : new ActorPolicyRequirement(policyGroups, typeGroups);
    }
}
