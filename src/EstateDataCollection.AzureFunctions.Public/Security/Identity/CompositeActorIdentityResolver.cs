using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.Common.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace EstateDataCollection.AzureFunctions.Public.Security.Identity;

public sealed class CompositeActorIdentityResolver(
    IEnumerable<IActorIdentityProvider> providers
) : IActorIdentityResolver
{
    private readonly IActorIdentityProvider[] _orderedProviders = (providers ?? [])
        .Where(p => p is not null)
        .OrderBy(p => p.Priority)
        .ToArray();

    public static CompositeActorIdentityResolver CreateDefault() =>
        new([new OAuth2ActorIdentityProvider(), new FaUApiSubscriptionKeyIdentityProvider()]);

    public ActorContext Resolve(
        HttpContext httpContext,
        PublicAuthOptions options,
        ActorContext? target = null,
        IHostEnvironment? hostEnvironment = null)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(options);

        var actor = target ?? new ActorContext();
        actor.Reset();

        var matches = new List<ActorIdentityMatch>(_orderedProviders.Length);
        foreach (var provider in _orderedProviders)
        {
            if (!provider.IsEnabledForMode(options.Mode))
            {
                continue;
            }

            var match = provider.TryResolve(httpContext, options, hostEnvironment);
            if (match is not null)
            {
                matches.Add(match);
            }
        }

        if (matches.Count == 0)
        {
            return actor;
        }

        var oauthMatch = matches.FirstOrDefault(m =>
            string.Equals(m.ProviderName, OAuth2ActorIdentityProvider.Name, StringComparison.OrdinalIgnoreCase));
        var subMatch = matches.FirstOrDefault(m =>
            string.Equals(m.ProviderName, FaUApiSubscriptionKeyIdentityProvider.Name, StringComparison.OrdinalIgnoreCase));

        if (options.Mode == PublicAuthMode.OAuth2AndSubscriptionKey &&
            (oauthMatch is null || subMatch is null))
        {
            return actor;
        }

        var primary = matches[0];

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["authProvider"] = primary.ProviderName,
            ["authProviders"] = string.Join(",", matches.Select(m => m.ProviderName)),
            ["authMechanic"] = primary.AuthMechanic,
            ["oauthPresent"] = oauthMatch is not null ? "true" : "false",
            ["subscriptionPresent"] = subMatch is not null ? "true" : "false"
        };

        // Merge provider-specific metadata (earlier/higher-priority providers win on key collision)
        foreach (var match in matches)
        {
            if (match.Metadata is { Count: > 0 })
            {
                foreach (var (key, value) in match.Metadata)
                {
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        metadata.TryAdd(key, value);
                    }
                }
            }
        }

        // Security: when a cryptographically verified OAuth2 identity is present, never allow lower-priority
        // gateway-forwarded headers (X-FaUAPI-Organisation-Id / X-FaUAPI-Actor-Type) from FaUApiSubscriptionKey
        // to supply or override OrganisationId / ActorTypeHint.
        var authoritativeMatches = oauthMatch is not null
            ? matches.Where(m => !string.Equals(m.AuthMechanic, "SubscriptionKey", StringComparison.OrdinalIgnoreCase)).ToList()
            : matches;

        var orgClaim = authoritativeMatches.Select(m => m.OrganisationId).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        if (!string.IsNullOrWhiteSpace(orgClaim))
        {
            metadata["organisationId"] = orgClaim.Trim();
        }

        var actorTypeHint = authoritativeMatches.Select(m => m.ActorTypeHint).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        if (!string.IsNullOrWhiteSpace(actorTypeHint))
        {
            metadata["actorType"] = actorTypeHint.Trim();
        }

        var resolvedId = matches.Select(m => m.ActorId).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
                         ?? "fauapi-actor";
        var resolvedName = matches.Select(m => m.ActorName).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        var subscriptionId = matches.Select(m => m.SubscriptionId).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        var subscriptionName = matches.Select(m => m.SubscriptionName).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        var roles = matches
            .Where(m => m.Roles is { Count: > 0 })
            .SelectMany(m => m.Roles!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var scopes = matches
            .Where(m => m.Scopes is { Count: > 0 })
            .SelectMany(m => m.Scopes!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var authType = oauthMatch is not null && subMatch is not null
            ? "FaUApiOAuth2+SubscriptionKey"
            : primary.AuthenticationType;

        actor.SetActor(
            actorId: resolvedId,
            authenticationType: authType,
            actorName: resolvedName,
            subscriptionId: subscriptionId,
            subscriptionName: subscriptionName,
            metadata: metadata,
            roles: roles.Length > 0 ? roles : null,
            scopes: scopes.Length > 0 ? scopes : null);

        return actor;
    }
}
