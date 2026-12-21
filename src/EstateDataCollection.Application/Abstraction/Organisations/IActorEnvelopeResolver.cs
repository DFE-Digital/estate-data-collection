using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.Abstraction.Organisations;

/// <summary>
/// Resolves a canonical <see cref="ActorEnvelope"/> for an authenticated <see cref="IActorContext"/>
/// from persisted <see cref="OrganisationEnvelope"/> records, configured actor-to-organisation mappings,
/// DSI/OAuth organisation claims, or backwards-compatible <see cref="IActorContext.ActorId"/> fallback.
/// </summary>
public interface IActorEnvelopeResolver : IApplication
{
    Task<Result<ActorEnvelope>> ResolveAsync(
        IActorContext actor,
        IReadOnlyDictionary<string, string>? configuredActorOrgMap = null,
        CancellationToken cancellationToken = default);
}
