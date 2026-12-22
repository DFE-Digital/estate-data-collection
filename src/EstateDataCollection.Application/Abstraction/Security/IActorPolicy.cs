using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.Abstraction.Security;

/// <summary>
/// Priority-ordered actor authorisation policy resolved for an authenticated caller
/// (adapted from the <c>IProvider</c> strategy + fail-closed <c>Null</c> fallback pattern).
/// Decoupled from authentication mechanics so adding new auth providers or new actor types
/// (e.g. Surveyor, QA Reviewer, Trust) requires zero changes to existing use cases or workflow steps.
/// </summary>
public interface IActorPolicy
{
    /// <summary>
    /// Resolution precedence (lower value is evaluated first).
    /// </summary>
    int Priority { get; }

    /// <summary>
    /// Canonical <see cref="ActorType"/> handled by this policy.
    /// </summary>
    ActorType ActorType { get; }

    /// <summary>
    /// Stable lowercase policy identifier emitted in telemetry, audit logs, and diagnostics.
    /// </summary>
    string PolicyName { get; }

    /// <summary>
    /// Determines whether this policy governs the given authenticated actor.
    /// </summary>
    bool IsMatch(IActorContext actor);

    /// <summary>
    /// Evaluates baseline platform entry eligibility for this actor (authentication state,
    /// active organisation status, and policy-specific prerequisites).
    /// </summary>
    Task<Result> CanAccessAsync(
        IActorContext actor,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates resource-level authorisation against guard-resolved security traits.
    /// </summary>
    Task<Result> AuthoriseAsync(
        IActorContext actor,
        SecurityResource resource,
        CancellationToken cancellationToken = default);
}
