using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Policies;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.Security.Requirements;

/// <summary>
/// Declarative actor policy and actor-type requirement evaluated against a resolved <see cref="IActorPolicy"/>
/// (mirroring <c>ProviderRequirement</c>). Rejects <see cref="NullActorPolicy"/> fail-closed.
/// Multiple policy-type or actor-type groups follow AND-of-ORs semantics (matching <c>[RequireRoles]</c>).
/// </summary>
public sealed class ActorPolicyRequirement
{
    public IReadOnlyList<IReadOnlyList<Type>> PolicyTypeRequirements { get; }

    public IReadOnlyList<IReadOnlyList<ActorType>> ActorTypeRequirements { get; }

    public bool HasConstraints =>
        PolicyTypeRequirements.Count > 0 || ActorTypeRequirements.Count > 0;

    public ActorPolicyRequirement(
        IReadOnlyList<IReadOnlyList<Type>>? policyTypeRequirements = null,
        IReadOnlyList<IReadOnlyList<ActorType>>? actorTypeRequirements = null)
    {
        PolicyTypeRequirements = policyTypeRequirements is { Count: > 0 }
            ? policyTypeRequirements.Where(g => g.Count > 0).ToArray()
            : [];
        ActorTypeRequirements = actorTypeRequirements is { Count: > 0 }
            ? actorTypeRequirements.Where(g => g.Count > 0).ToArray()
            : [];
    }

    public static ActorPolicyRequirement Empty { get; } = new();

    public static ActorPolicyRequirement ForPolicies(params Type[] allowedPolicies)
    {
        var filtered = allowedPolicies.Where(t => t is not null).Distinct().ToArray();
        return filtered.Length == 0
            ? Empty
            : new ActorPolicyRequirement(policyTypeRequirements: [filtered]);
    }

    public static ActorPolicyRequirement ForActorTypes(params ActorType[] allowedActorTypes)
    {
        var filtered = allowedActorTypes.Where(t => t != ActorType.Unknown && Enum.IsDefined(t)).Distinct().ToArray();
        return filtered.Length == 0
            ? Empty
            : new ActorPolicyRequirement(actorTypeRequirements: [filtered]);
    }

    public bool IsPolicyAllowed(IActorPolicy? policy)
    {
        if (policy is null or NullActorPolicy || policy.ActorType == ActorType.Unknown)
        {
            return false;
        }

        foreach (var group in PolicyTypeRequirements)
        {
            if (!group.Any(t => t.IsInstanceOfType(policy)))
            {
                return false;
            }
        }

        foreach (var group in ActorTypeRequirements)
        {
            if (!group.Contains(policy.ActorType))
            {
                return false;
            }
        }

        return true;
    }

    public Result Evaluate(IActorPolicy? policy)
    {
        if (policy is null or NullActorPolicy || policy.ActorType == ActorType.Unknown)
        {
            return Error.Forbidden(ErrorCodes.ActorPolicyUnrecognised);
        }

        return IsPolicyAllowed(policy)
            ? Result.Success()
            : Error.Forbidden(ErrorCodes.ActorPolicyNotPermitted);
    }
}
