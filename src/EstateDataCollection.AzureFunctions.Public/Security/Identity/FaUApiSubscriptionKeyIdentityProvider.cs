using System.Security.Cryptography;
using System.Text;
using EstateDataCollection.AzureFunctions.Public.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace EstateDataCollection.AzureFunctions.Public.Security.Identity;

/// <summary>
/// Extracts non-secret caller identity from DfE Find and Use an API (FaUAPI / APIM) subscription
/// keys (hashed into non-reversible SHA-256 fingerprints) and gateway-forwarded metadata headers
/// (honoured exclusively when <see cref="PublicAuthOptions.EffectiveTrustGatewayIdentityHeaders"/> is true).
/// </summary>
public sealed class FaUApiSubscriptionKeyIdentityProvider : IActorIdentityProvider
{
    public const string Name = "FaUApiSubscriptionKey";

    public int Priority => 20;

    public string ProviderName => Name;

    public bool IsEnabledForMode(PublicAuthMode mode) => mode != PublicAuthMode.OAuth2;

    public ActorIdentityMatch? TryResolve(
        HttpContext httpContext,
        PublicAuthOptions options,
        IHostEnvironment? hostEnvironment = null)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(options);

        if (!IsEnabledForMode(options.Mode))
        {
            return null;
        }

        var request = httpContext.Request;
        string? subscriptionId = null;
        string? subscriptionName = null;
        string? gatewayOrgId = null;
        string? gatewayActorType = null;

        if (options.EffectiveTrustGatewayIdentityHeaders)
        {
            subscriptionId = ReadHeader(request.Headers, options.SubscriptionIdHeader);
            subscriptionName = ReadHeader(request.Headers, options.SubscriptionNameHeader);
            gatewayOrgId = ReadHeader(request.Headers, options.OrganisationIdHeader);
            gatewayActorType = ReadHeader(request.Headers, options.ActorTypeHeader);
        }

        var rawSubscriptionKey = ReadSubscriptionKey(request, options, hostEnvironment);
        var keyFingerprint = !string.IsNullOrWhiteSpace(rawSubscriptionKey)
            ? ComputeKeyFingerprint(rawSubscriptionKey)
            : null;

        if (string.IsNullOrWhiteSpace(subscriptionId) && string.IsNullOrWhiteSpace(keyFingerprint))
        {
            return null;
        }

        var mappedName = OAuth2ActorIdentityProvider.LookupActorName(
            options,
            subscriptionId,
            keyFingerprint,
            rawSubscriptionKey);

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(keyFingerprint))
        {
            metadata["keyFingerprint"] = keyFingerprint;
        }

        return new ActorIdentityMatch(
            ProviderName: Name,
            AuthMechanic: "SubscriptionKey",
            AuthenticationType: "FaUApiSubscriptionKey",
            ActorId: !string.IsNullOrWhiteSpace(subscriptionId) ? subscriptionId : keyFingerprint,
            ActorName: !string.IsNullOrWhiteSpace(subscriptionName) ? subscriptionName : mappedName,
            SubscriptionId: subscriptionId,
            SubscriptionName: !string.IsNullOrWhiteSpace(subscriptionName) ? subscriptionName : mappedName,
            OrganisationId: gatewayOrgId,
            ActorTypeHint: gatewayActorType,
            Metadata: metadata);
    }

    public static string ComputeKeyFingerprint(string rawSubscriptionKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawSubscriptionKey);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawSubscriptionKey.Trim()));
        var hex = Convert.ToHexString(hash).ToLowerInvariant();
        return $"fauapi-key:{hex[..12]}";
    }

    private static string? ReadSubscriptionKey(
        HttpRequest request,
        PublicAuthOptions options,
        IHostEnvironment? hostEnvironment)
    {
        var headerVal = ReadHeader(request.Headers, options.SubscriptionKeyHeader);
        if (!string.IsNullOrWhiteSpace(headerVal))
        {
            return headerVal;
        }

        if (options.IsSubscriptionKeyQueryParamAllowed(hostEnvironment) &&
            !string.IsNullOrWhiteSpace(options.SubscriptionKeyQueryParam) &&
            request.Query.TryGetValue(options.SubscriptionKeyQueryParam, out var queryVal) &&
            !string.IsNullOrWhiteSpace(queryVal))
        {
            return queryVal.ToString().Trim();
        }

        return null;
    }

    private static string? ReadHeader(IHeaderDictionary headers, string headerName)
    {
        if (string.IsNullOrWhiteSpace(headerName))
        {
            return null;
        }

        return headers.TryGetValue(headerName, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.ToString().Trim()
            : null;
    }
}
