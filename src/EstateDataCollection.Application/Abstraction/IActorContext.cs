using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.Abstraction;

/// <summary>
/// Represents the authenticated machine/organisation actor (e.g. a surveyor system calling via
/// DfE Find and Use an API / APIM subscription key or OAuth 2.0 client_credentials token)
/// for the current request scope.
/// </summary>
public interface IActorContext
{
    bool IsAuthenticated { get; }

    /// <summary>
    /// Stable non-secret actor identifier (e.g. FaUAPI subscription ID, OAuth client/app ID,
    /// or non-reversible SHA-256 fingerprint prefix of the subscription key).
    /// </summary>
    string? ActorId { get; }

    /// <summary>
    /// Friendly display name for the surveyor / consumer organisation when known.
    /// </summary>
    string? ActorName { get; }

    /// <summary>
    /// FaUAPI / APIM subscription identifier if supplied or mapped.
    /// </summary>
    string? SubscriptionId { get; }

    /// <summary>
    /// FaUAPI / APIM subscription display name if forwarded by the gateway.
    /// </summary>
    string? SubscriptionName { get; }

    /// <summary>
    /// Authentication scheme used (e.g. "FaUApiSubscriptionKey", "FaUApiOAuth2", "Anonymous").
    /// </summary>
    string AuthenticationType { get; }

    /// <summary>
    /// Application roles granted to the authenticated OAuth 2.0 principal, when present.
    /// </summary>
    IReadOnlyList<string> Roles { get; }

    /// <summary>
    /// Delegated OAuth 2.0 scopes granted to the authenticated principal, when present.
    /// </summary>
    IReadOnlyList<string> Scopes { get; }

    /// <summary>
    /// Non-secret metadata attributes associated with the actor (safe for telemetry and audit logs).
    /// </summary>
    IReadOnlyDictionary<string, string> Metadata { get; }

    /// <summary>
    /// Concise formatted actor string persisted to submission audit entries, or null when anonymous.
    /// </summary>
    string? AuditActorDisplay { get; }

    /// <summary>
    /// Canonical resolved organisation key (from <see cref="ActorEnvelope"/> when resolved), or null.
    /// </summary>
    string? OrganisationKey => ActorEnvelope?.OrgKey;

    /// <summary>
    /// Resolved organisation envelope attached for the current request scope, when populated.
    /// </summary>
    ActorEnvelope? ActorEnvelope => null;

    /// <summary>
    /// Canonical resolved actor classification for the current request scope.
    /// </summary>
    ActorType ActorType => ActorEnvelope?.ActorType ?? ActorType.Unknown;

    /// <summary>
    /// Resolved governing <see cref="IActorPolicy"/> for the current request scope, when populated.
    /// </summary>
    IActorPolicy? ActorPolicy => null;

    /// <summary>
    /// Name of the primary authentication identity provider that authenticated this actor
    /// (e.g. <c>OAuth2</c>, <c>FaUApiSubscriptionKey</c>), when known.
    /// </summary>
    string? AuthProvider => Metadata is not null && Metadata.TryGetValue("authProvider", out var p) ? p : null;
}
