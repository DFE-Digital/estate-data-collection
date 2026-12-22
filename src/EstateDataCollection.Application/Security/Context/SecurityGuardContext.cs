using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Targets;

namespace EstateDataCollection.Application.Security.Context;

/// <summary>
/// Execution context passed into each <see cref="ISecurityGuard"/> during pre-execution evaluation.
/// </summary>
public sealed record SecurityGuardContext(
    IGuardedRequest Request,
    SecurityGuardTarget? Target,
    IActorContext? Actor,
    IActorPolicy Policy);
