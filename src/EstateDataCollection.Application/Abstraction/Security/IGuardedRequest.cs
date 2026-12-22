using EstateDataCollection.Application.Security.Decorators;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.Abstraction.Security;

/// <summary>
/// Unified marker contract for use-case requests that participate in automatic pre-execution
/// security evaluation via <see cref="SecurityGuardDecorator{TResult, TRequest}"/>.
/// Supports any current or future clustered route (e.g. <c>submission</c>, <c>batch</c>,
/// <c>tqm-results</c>, <c>contracts</c>) without proliferating resource-specific marker interfaces.
/// </summary>
public interface IGuardedRequest
{
    /// <summary>
    /// When <see langword="true"/>, unauthenticated requests are rejected even if middleware auth is disabled.
    /// Defaults to <see langword="false"/> so local/anonymous development configurations continue to function
    /// while authenticated callers are always strictly authorised.
    /// </summary>
    bool RequiresAuthenticatedActor => false;

    /// <summary>
    /// Optional explicit allowlist of <see cref="IActorPolicy"/> implementation types permitted for this request.
    /// </summary>
    IReadOnlyList<Type>? AllowedActorPolicies => null;

    /// <summary>
    /// Optional explicit allowlist of <see cref="ActorType"/> values permitted for this request.
    /// </summary>
    IReadOnlyList<ActorType>? AllowedActorTypes => null;

    /// <summary>
    /// Optional resource target to load and authorise before the use case executes
    /// (for example a session/submission target or schema/contract target).
    /// When <see langword="null"/>, only baseline actor/policy and declarative attribute guards run.
    /// </summary>
    SecurityGuardTarget? SecurityTarget => null;
}
