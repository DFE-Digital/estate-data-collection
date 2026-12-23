using EstateDataCollection.Common.Markers;
using EstateDataCollection.Domain.Organisations;
using Microsoft.Extensions.Hosting;

namespace EstateDataCollection.AzureFunctions.Public.Options;

public sealed class PublicAuthOptions : IOption<PublicAuthOptions>
{
    private PublicAuthMode? _mode;
    private bool? _enabled;

    public static string SectionName => "Security:PublicAuth";

    /// <summary>
    /// Opt out of eager startup crashes so the Functions host can always deploy, sync triggers,
    /// and serve anonymous health/OpenAPI routes while failing closed on protected routes at runtime.
    /// </summary>
    public static bool ValidateOnStart => false;

    /// <summary>
    /// Authentication mode enforced by the Public Functions host.
    /// Defaults to <see cref="PublicAuthMode.Disabled"/> in local Development/Testing;
    /// non-Development/Testing environments fail closed at runtime with HTTP 503 on protected routes
    /// unless a hardened mode is configured.
    /// </summary>
    public PublicAuthMode Mode
    {
        get
        {
            if (_mode.HasValue)
            {
                return _mode.Value;
            }

            return _enabled == true
                ? PublicAuthMode.SubscriptionKeyOrOAuth2
                : PublicAuthMode.Disabled;
        }
        init => _mode = value;
    }

    /// <summary>
    /// Legacy boolean toggle retained for backwards-compatible config and tests.
    /// Setting <c>Enabled = true</c> without specifying <see cref="Mode"/> resolves to
    /// <see cref="PublicAuthMode.SubscriptionKeyOrOAuth2"/>.
    /// </summary>
    public bool Enabled
    {
        get => _enabled ?? (_mode.HasValue && _mode.Value != PublicAuthMode.Disabled);
        init => _enabled = value;
    }

    internal bool HasConflictingLegacyToggle =>
        _mode == PublicAuthMode.Disabled && _enabled == true;

    /// <summary>
    /// When true and <see cref="Mode"/> is not <see cref="PublicAuthMode.Disabled"/>,
    /// requests without an identifiable actor on protected public endpoints are rejected with HTTP 401 (`application/problem+json`).
    /// </summary>
    public bool RequireActorOnAuthenticatedRoutes { get; init; } = true;

    /// <summary>
    /// Controls whether forwarded APIM identity headers (`X-FaUAPI-Subscription-Id`, `X-FaUAPI-Subscription-Name`)
    /// are trusted. Defaults to true unless <see cref="Mode"/> is <see cref="PublicAuthMode.OAuth2"/>.
    /// </summary>
    public bool? TrustGatewayIdentityHeaders { get; init; }

    public bool EffectiveTrustGatewayIdentityHeaders =>
        TrustGatewayIdentityHeaders ?? (Mode != PublicAuthMode.OAuth2);

    /// <summary>
    /// Controls whether `?subscription-key=` query-string credentials are accepted.
    /// Defaults to false in non-Development/Testing environments to prevent key leakage in URLs and access logs.
    /// </summary>
    public bool? AllowSubscriptionKeyQueryParam { get; init; }

    public bool IsSubscriptionKeyQueryParamAllowed(IHostEnvironment? hostEnvironment)
    {
        if (AllowSubscriptionKeyQueryParam.HasValue)
        {
            return AllowSubscriptionKeyQueryParam.Value;
        }

        return hostEnvironment is not null &&
               (hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Testing"));
    }

    /// <summary>
    /// Expected OAuth 2.0 / Entra ID token issuer (`iss`).
    /// </summary>
    public string? Issuer { get; init; }

    /// <summary>
    /// Optional additional valid OAuth 2.0 issuers (`iss`).
    /// </summary>
    public string[] ValidIssuers { get; init; } = [];

    /// <summary>
    /// Expected OAuth 2.0 / Entra ID audience (`aud`).
    /// </summary>
    public string? Audience { get; init; }

    /// <summary>
    /// Optional additional valid OAuth 2.0 audiences (`aud`).
    /// </summary>
    public string[] ValidAudiences { get; init; } = [];

    /// <summary>
    /// OpenID Connect discovery metadata document URL (`/.well-known/openid-configuration`).
    /// Must use HTTPS in hosted environments.
    /// </summary>
    public string? OidcDiscoveryUrl { get; init; }

    /// <summary>
    /// Optional delegated OAuth 2.0 scopes (`scp` / `scope`) required on Bearer tokens.
    /// </summary>
    public string[] RequiredScopes { get; init; } = [];

    /// <summary>
    /// Optional application roles (`roles` / `role`) required on M2M `client_credentials` Bearer tokens.
    /// </summary>
    public string[] RequiredRoles { get; init; } = [];

    /// <summary>
    /// Allowed JWT clock skew in seconds (0 to 600). Defaults to 60.
    /// </summary>
    public int ClockSkewSeconds { get; init; } = 60;

    /// <summary>
    /// Enforces HTTPS for OIDC discovery metadata retrieval. Defaults to true.
    /// </summary>
    public bool RequireHttpsMetadata { get; init; } = true;

    /// <summary>
    /// Primary HTTP header carrying the FaUAPI / APIM subscription key.
    /// </summary>
    public string SubscriptionKeyHeader { get; init; } = "Ocp-Apim-Subscription-Key";

    /// <summary>
    /// Optional query parameter carrying the FaUAPI / APIM subscription key.
    /// </summary>
    public string SubscriptionKeyQueryParam { get; init; } = "subscription-key";

    /// <summary>
    /// HTTP header forwarded by FaUAPI / APIM inbound policy containing the APIM subscription ID.
    /// </summary>
    public string SubscriptionIdHeader { get; init; } = "X-FaUAPI-Subscription-Id";

    /// <summary>
    /// HTTP header forwarded by FaUAPI / APIM inbound policy containing the APIM subscription/surveyor name.
    /// </summary>
    public string SubscriptionNameHeader { get; init; } = "X-FaUAPI-Subscription-Name";

    /// <summary>
    /// HTTP header forwarded by FaUAPI / APIM inbound policy containing the OAuth client / consumer ID.
    /// </summary>
    public string ClientIdHeader { get; init; } = "X-FaUAPI-Client-Id";

    /// <summary>
    /// Optional HTTP header forwarded by FaUAPI / APIM inbound policy containing a canonical
    /// organisation identifier (e.g. <c>so-acme-estates</c>).
    /// Only honoured when <see cref="EffectiveTrustGatewayIdentityHeaders"/> is true.
    /// </summary>
    public string OrganisationIdHeader { get; init; } = "X-FaUAPI-Organisation-Id";

    /// <summary>
    /// Optional HTTP header forwarded by FaUAPI / APIM inbound policy declaring the caller's
    /// <see cref="ActorType"/> (e.g. <c>Surveyor</c>).
    /// Only honoured when <see cref="EffectiveTrustGatewayIdentityHeaders"/> is true.
    /// </summary>
    public string ActorTypeHeader { get; init; } = "X-FaUAPI-Actor-Type";

    /// <summary>
    /// Default <see cref="ActorType"/> assigned to authenticated Public API callers when neither a persisted
    /// <see cref="OrganisationEnvelope"/>, <see cref="ActorTypeMap"/>, nor identity-provider claim/role specifies one.
    /// Defaults to <see cref="ActorType.Surveyor"/> for smooth migration; set to <see cref="ActorType.Unknown"/>
    /// to require explicit actor-type declarations and fail closed via <c>NullActorPolicy</c>.
    /// </summary>
    public ActorType DefaultActorType { get; init; } = ActorType.Surveyor;

    /// <summary>
    /// Optional lookup mapping an OAuth client ID, FaUAPI subscription ID, or key fingerprint (<c>fauapi-key:{hash}</c>)
    /// to a canonical organisation key (<c>OrgKey</c>), consolidating multiple or rotated credentials under one tenant.
    /// </summary>
    public Dictionary<string, string> ActorOrganisationMap { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Optional lookup mapping a canonical <c>OrgKey</c>, OAuth client ID, FaUAPI subscription ID,
    /// or key fingerprint to an <see cref="ActorType"/> name (e.g. <c>Surveyor</c>).
    /// </summary>
    public Dictionary<string, string> ActorTypeMap { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Optional lookup mapping an OAuth client ID, FaUAPI subscription ID, or key fingerprint (<c>fauapi-key:{hash}</c>)
    /// to a friendly surveyor / organisation display name.
    /// Raw keys are never written to audit logs or telemetry.
    /// </summary>
    public Dictionary<string, string> ActorNameMap { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Legacy alias for <see cref="ActorNameMap"/>; entries from both maps are checked during actor resolution.
    /// </summary>
    public Dictionary<string, string> SubscriptionKeySurveyorMap { get; init; } = new(StringComparer.Ordinal);
}
