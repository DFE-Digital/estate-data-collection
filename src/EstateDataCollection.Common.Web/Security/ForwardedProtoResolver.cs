using System.Net;
using Microsoft.AspNetCore.Http;

namespace EstateDataCollection.Common.Web.Security;

/// <summary>
/// Resolves the effective HTTP scheme and client IP while respecting configured trusted reverse-proxy
/// IP/CIDR boundaries so direct untrusted callers cannot spoof <c>X-Forwarded-Proto</c> or <c>X-Forwarded-For</c>.
/// </summary>
public static class ForwardedProtoResolver
{
    public static string ResolveEffectiveScheme(
        HttpRequest request,
        IReadOnlyList<string>? trustedProxyAddresses = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (IsFromTrustedProxy(request.HttpContext, trustedProxyAddresses))
        {
            var forwardedProto = request.Headers["X-Forwarded-Proto"].ToString();
            if (!string.IsNullOrWhiteSpace(forwardedProto))
            {
                var first = forwardedProto
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault();

                if (first is not null &&
                    (string.Equals(first, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(first, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
                {
                    return first;
                }
            }
        }

        return string.IsNullOrWhiteSpace(request.Scheme) ? Uri.UriSchemeHttps : request.Scheme;
    }

    public static bool IsEffectiveHttps(
        HttpRequest request,
        IReadOnlyList<string>? trustedProxyAddresses = null)
    {
        return request.IsHttps ||
               string.Equals(
                   ResolveEffectiveScheme(request, trustedProxyAddresses),
                   Uri.UriSchemeHttps,
                   StringComparison.OrdinalIgnoreCase);
    }

    public static string ResolveClientIp(
        HttpContext httpContext,
        IReadOnlyList<string>? trustedProxyAddresses = null)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (IsFromTrustedProxy(httpContext, trustedProxyAddresses))
        {
            var forwardedFor = httpContext.Request.Headers["X-Forwarded-For"].ToString();
            if (!string.IsNullOrWhiteSpace(forwardedFor))
            {
                var first = forwardedFor
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(first))
                {
                    return first;
                }
            }
        }

        return httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    public static bool IsFromTrustedProxy(
        HttpContext? httpContext,
        IReadOnlyList<string>? trustedProxyAddresses)
    {
        // When no explicit trusted proxy list is configured, maintain compatibility with Azure App Service /
        // Functions / Front Door managed ingress where forwarded headers are injected by the platform.
        if (trustedProxyAddresses is null || trustedProxyAddresses.Count == 0)
        {
            return true;
        }

        var hasAnyConfiguredEntry = false;
        var remoteIp = httpContext?.Connection.RemoteIpAddress;

        foreach (var rawEntry in trustedProxyAddresses)
        {
            if (string.IsNullOrWhiteSpace(rawEntry))
            {
                continue;
            }

            hasAnyConfiguredEntry = true;
            if (remoteIp is null)
            {
                return false;
            }

            var trimmed = rawEntry.Trim();
            if (trimmed.Contains('/', StringComparison.Ordinal))
            {
                if (IPNetwork.TryParse(trimmed, out var network) && MatchesNetwork(network, remoteIp))
                {
                    return true;
                }
            }
            else if (IPAddress.TryParse(trimmed, out var exactIp) && MatchesIp(exactIp, remoteIp))
            {
                return true;
            }
        }

        return !hasAnyConfiguredEntry;
    }

    private static bool MatchesNetwork(IPNetwork network, IPAddress candidate)
    {
        if (network.Contains(candidate))
        {
            return true;
        }

        if (candidate.IsIPv4MappedToIPv6)
        {
            return network.Contains(candidate.MapToIPv4());
        }

        return false;
    }

    private static bool MatchesIp(IPAddress expected, IPAddress candidate)
    {
        if (expected.Equals(candidate))
        {
            return true;
        }

        if (candidate.IsIPv4MappedToIPv6 && expected.Equals(candidate.MapToIPv4()))
        {
            return true;
        }

        if (expected.IsIPv4MappedToIPv6 && expected.MapToIPv4().Equals(candidate))
        {
            return true;
        }

        return false;
    }
}
