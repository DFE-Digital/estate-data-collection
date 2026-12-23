using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Domain.Organisations;

/// <summary>
/// Canonical caller / consumer actor classification resolved from persisted
/// <see cref="OrganisationEnvelope"/> records, configured actor-type maps, or
/// authentication-provider-verified claims.
/// Extensible for future consumer personas (for example QA reviewers or establishment groups)
/// by adding an enum value and a matching <c>IActorPolicy</c> implementation.
/// </summary>
[JsonConverter(typeof(FallbackStringEnumJsonConverter<ActorType>))]
public enum ActorType
{
    /// <summary>
    /// Unclassified or unrecognised actor type; resolves to fail-closed <c>NullActorPolicy</c>.
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// Surveyor Organisation (SO) M2M consumer submitting and managing draft/finalised data collections.
    /// </summary>
    Surveyor = 1
}
