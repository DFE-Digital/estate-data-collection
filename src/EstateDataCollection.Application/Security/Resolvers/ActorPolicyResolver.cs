using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Policies;

namespace EstateDataCollection.Application.Security.Resolvers;

/// <summary>
/// Resolves the highest-precedence matching <see cref="IActorPolicy"/> for an authenticated
/// <see cref="IActorContext"/>, falling back to fail-closed <see cref="NullActorPolicy.Instance"/>.
/// </summary>
public sealed class ActorPolicyResolver(IEnumerable<IActorPolicy> policies) : IActorPolicyResolver
{
    private readonly IActorPolicy[] _orderedPolicies = (policies ?? [])
        .Where(p => p is not null and not NullActorPolicy)
        .OrderBy(p => p.Priority)
        .ToArray();

    public IActorPolicy Resolve(IActorContext? actor)
    {
        if (actor is not { IsAuthenticated: true })
        {
            return NullActorPolicy.Instance;
        }

        if (actor.ActorPolicy is { } preResolved and not NullActorPolicy)
        {
            return preResolved;
        }

        return _orderedPolicies.FirstOrDefault(p => p.IsMatch(actor))
               ?? NullActorPolicy.Instance;
    }
}
