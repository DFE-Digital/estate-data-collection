using System.Text.Json.Serialization;

namespace EstateDataCollection.Common.Security;

/// <summary>
/// Non-secret DTO projection of an authenticated <c>IActorContext</c>,
/// safe for API endpoint responses and UI view models.
/// </summary>
/// <param name="ActorId">Stable non-secret identifier (OAuth client/app ID, FaUAPI subscription ID, or key fingerprint).</param>
/// <param name="ActorName">Friendly display name for the caller or consumer organisation, when known.</param>
/// <param name="AuthenticationType">Authentication scheme resolved for the request (for example, FaUApiOAuth2 or FaUApiSubscriptionKey).</param>
/// <param name="AuthMechanic">Primary authentication mechanic used (OAuth2 or SubscriptionKey), when known.</param>
/// <param name="SubscriptionId">FaUAPI / APIM subscription identifier, when present.</param>
/// <param name="SubscriptionName">FaUAPI / APIM subscription display name, when present.</param>
/// <param name="Roles">Application roles granted to the authenticated OAuth 2.0 principal, when present.</param>
/// <param name="Scopes">Delegated OAuth 2.0 scopes granted to the authenticated principal, when present.</param>
/// <param name="OrganisationKey">Canonical resolved organisation key from the caller's ActorEnvelope, when present.</param>
/// <param name="OrganisationName">Friendly organisation display name from the caller's ActorEnvelope, when present.</param>
/// <param name="ActorType">Resolved canonical actor type (for example Surveyor), when present.</param>
/// <param name="ActorPolicy">Resolved governing actor policy name (for example surveyor), when present.</param>
/// <param name="AuthProvider">Primary authentication identity provider name (for example OAuth2 or FaUApiSubscriptionKey), when present.</param>
public sealed record ActorContextDto(
    string? ActorId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActorName,
    string AuthenticationType,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AuthMechanic,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SubscriptionId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SubscriptionName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Roles = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Scopes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OrganisationKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OrganisationName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActorType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActorPolicy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AuthProvider = null);
