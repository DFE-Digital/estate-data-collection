using System.Security.Claims;
using EstateDataCollection.AzureFunctions.Public.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace EstateDataCollection.AzureFunctions.Public.Security.Identity;

/// <summary>
/// Extracts verified caller identity from a cryptographically validated OAuth 2.0 Bearer
/// <see cref="ClaimsPrincipal"/> populated by <c>JwtAuthMiddleware</c>.
/// </summary>
public sealed class OAuth2ActorIdentityProvider : IActorIdentityProvider
{
    public const string Name = "OAuth2";

    private static readonly string[] ClientIdClaimTypes =
    [
        "azp",
        "appid",
        "client_id",
        "oid",
        "http://schemas.microsoft.com/identity/claims/objectidentifier",
        "sub",
        ClaimTypes.NameIdentifier
    ];

    private static readonly string[] NameClaimTypes =
    [
        "name",
        "client_name",
        "preferred_username",
        ClaimTypes.Name
    ];

    private static readonly string[] RoleClaimTypes =
    [
        "roles",
        "role",
        ClaimTypes.Role,
        "http://schemas.microsoft.com/ws/2008/06/identity/claims/role"
    ];

    private static readonly string[] ScopeClaimTypes =
    [
        "scp",
        "scope",
        "http://schemas.microsoft.com/identity/claims/scope"
    ];

    private static readonly string[] OrganisationIdClaimTypes =
    [
        "organisation_id",
        "org_id"
    ];

    private static readonly string[] ActorTypeClaimTypes =
    [
        "actor_type",
        "actorType"
    ];

    public int Priority => 10;

    public string ProviderName => Name;

    public bool IsEnabledForMode(PublicAuthMode mode) => true;

    public ActorIdentityMatch? TryResolve(
        HttpContext httpContext,
        PublicAuthOptions options,
        IHostEnvironment? hostEnvironment = null)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(options);

        var principal = httpContext.User?.Identity?.IsAuthenticated == true
            ? httpContext.User
            : null;
        if (principal is null)
        {
            return null;
        }

        var clientId = FindFirstClaim(principal, ClientIdClaimTypes);
        var claimName = FindFirstClaim(principal, NameClaimTypes) ?? principal.Identity?.Name;
        var mappedName = LookupActorName(options, clientId);
        var roles = ExtractRoles(principal).ToArray();
        var scopes = ExtractScopes(principal).ToArray();
        var orgId = FindFirstClaim(principal, OrganisationIdClaimTypes);
        var actorType = FindFirstClaim(principal, ActorTypeClaimTypes);

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(clientId))
        {
            metadata["oauthClientId"] = clientId;
        }

        return new ActorIdentityMatch(
            ProviderName: Name,
            AuthMechanic: "OAuth2",
            AuthenticationType: "FaUApiOAuth2",
            ActorId: clientId,
            ActorName: FirstNonEmpty(mappedName, claimName),
            OrganisationId: orgId,
            ActorTypeHint: actorType,
            Roles: roles,
            Scopes: scopes,
            Metadata: metadata);
    }

    internal static string? LookupActorName(PublicAuthOptions options, params string?[] candidates)
    {
        var fromActorMap = LookupNameInMap(options.ActorNameMap, candidates);
        return !string.IsNullOrWhiteSpace(fromActorMap)
            ? fromActorMap
            : LookupNameInMap(options.SubscriptionKeySurveyorMap, candidates);
    }

    private static string? LookupNameInMap(IReadOnlyDictionary<string, string> map, params string?[] candidates)
    {
        if (map.Count == 0)
        {
            return null;
        }

        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) &&
                map.TryGetValue(candidate, out var name) &&
                !string.IsNullOrWhiteSpace(name))
            {
                return name.Trim();
            }
        }

        return null;
    }

    private static string? FindFirstClaim(ClaimsPrincipal principal, IEnumerable<string> claimTypes)
    {
        foreach (var claimType in claimTypes)
        {
            var val = principal.Claims.FirstOrDefault(c =>
                !string.IsNullOrWhiteSpace(c.Value) &&
                string.Equals(c.Type, claimType, StringComparison.OrdinalIgnoreCase))?.Value;
            if (!string.IsNullOrWhiteSpace(val))
            {
                return val.Trim();
            }
        }

        return null;
    }

    private static IEnumerable<string> ExtractRoles(ClaimsPrincipal principal)
    {
        return principal.Claims
            .Where(c => !string.IsNullOrWhiteSpace(c.Value) &&
                        RoleClaimTypes.Any(rt => string.Equals(c.Type, rt, StringComparison.OrdinalIgnoreCase)))
            .Select(c => c.Value.Trim());
    }

    private static IEnumerable<string> ExtractScopes(ClaimsPrincipal principal)
    {
        return principal.Claims
            .Where(c => !string.IsNullOrWhiteSpace(c.Value) &&
                        ScopeClaimTypes.Any(st => string.Equals(c.Type, st, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }
}
