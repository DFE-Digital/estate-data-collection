using EstateDataCollection.Common.Markers;

namespace EstateDataCollection.Application.Abstraction.Security;

/// <summary>
/// Resolves the governing <see cref="IActorPolicy"/> for an <see cref="IActorContext"/>
/// in <see cref="IActorPolicy.Priority"/> order, falling back to fail-closed <c>NullActorPolicy</c>.
/// </summary>
public interface IActorPolicyResolver : IApplication
{
    IActorPolicy Resolve(IActorContext? actor);
}
