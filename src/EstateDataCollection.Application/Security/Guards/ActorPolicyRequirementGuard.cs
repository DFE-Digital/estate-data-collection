using System.Reflection;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Application.Security.Requirements;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Security.Guards;

/// <summary>
/// Evaluates baseline <see cref="IActorPolicy.CanAccessAsync"/> and any declarative
/// <see cref="RequireActorPoliciesAttribute"/> / <see cref="RequireActorTypesAttribute"/> or
/// <see cref="IGuardedRequest"/> constraints before resource-specific guards run.
/// </summary>
public sealed class ActorPolicyRequirementGuard : ISecurityGuard
{
    public int Priority => 10;

    public bool CanEvaluate(SecurityGuardContext guardContext) => true;

    public async Task<Result> EvaluateAsync(
        SecurityGuardContext guardContext,
        CancellationToken cancellationToken = default)
    {
        var guarded = guardContext.Request;
        var requirement = BuildRequirement(guarded);

        if (guardContext.Actor is not { IsAuthenticated: true })
        {
            if (guarded.RequiresAuthenticatedActor || requirement.HasConstraints)
            {
                return Error.Unauthorised("Auth.Unauthorised", "An authenticated actor is required.");
            }

            return Result.Success();
        }

        var baseline = await guardContext.Policy.CanAccessAsync(guardContext.Actor, cancellationToken);
        if (baseline.IsFailure)
        {
            return baseline;
        }

        if (requirement.HasConstraints)
        {
            var requirementResult = requirement.Evaluate(guardContext.Policy);
            if (requirementResult.IsFailure)
            {
                ExecutionScope.Current?.SetAuditOutcome(
                    outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
                    httpStatus: 403,
                    message: requirementResult.Error.Description ?? ErrorMessages.ActorPolicyNotPermitted);
                return requirementResult;
            }
        }

        return Result.Success();
    }

    private static ActorPolicyRequirement BuildRequirement(IGuardedRequest guarded)
    {
        var policyGroups = new List<IReadOnlyList<Type>>();
        var actorTypeGroups = new List<IReadOnlyList<ActorType>>();

        if (guarded.AllowedActorPolicies is { Count: > 0 } directPolicies)
        {
            policyGroups.Add(directPolicies);
        }

        if (guarded.AllowedActorTypes is { Count: > 0 } directTypes)
        {
            actorTypeGroups.Add(directTypes);
        }

        var requestType = guarded.GetType();
        foreach (var attr in requestType.GetCustomAttributes<RequireActorPoliciesAttribute>(inherit: true))
        {
            if (attr.PolicyTypes.Count > 0)
            {
                policyGroups.Add(attr.PolicyTypes);
            }
        }

        foreach (var attr in requestType.GetCustomAttributes<RequireActorTypesAttribute>(inherit: true))
        {
            if (attr.ActorTypes.Count > 0)
            {
                actorTypeGroups.Add(attr.ActorTypes);
            }
        }

        return policyGroups.Count == 0 && actorTypeGroups.Count == 0
            ? ActorPolicyRequirement.Empty
            : new ActorPolicyRequirement(policyGroups, actorTypeGroups);
    }
}
