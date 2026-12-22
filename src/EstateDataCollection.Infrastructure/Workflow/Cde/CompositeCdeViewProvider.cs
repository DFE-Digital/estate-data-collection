using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Models.Cde;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Workflow.Cde;

/// <summary>
/// Multi-connector <see cref="ICdeViewProvider"/> router coordinating registered
/// <see cref="ICdeViewConnector"/> implementations so hosted CSV views (<c>blob-static</c>)
/// and future live CDE connectors (Databricks / Fabric / HTTP) can coexist and migrate
/// per view via <c>CdeView:ViewRoutes</c> without schema changes.
/// </summary>
public sealed class CompositeCdeViewProvider(
    IEnumerable<ICdeViewConnector> connectors,
    IOptions<CdeViewOptions> options
) : ICdeViewProvider
{
    private readonly ICdeViewConnector[] _orderedConnectors = (connectors ?? [])
        .Where(c => c is not null)
        .OrderBy(c => c.Priority)
        .ToArray();

    private readonly Dictionary<string, ICdeViewConnector> _connectorsByName = (connectors ?? [])
        .Where(c => c is not null && !string.IsNullOrWhiteSpace(c.ConnectorName))
        .GroupBy(c => c.ConnectorName.Trim(), StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.OrderBy(c => c.Priority).First(), StringComparer.OrdinalIgnoreCase);

    private readonly CdeViewOptions _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;

    public Task<Result<CdeViewResponse>> QueryViewAsync(
        CdeViewQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.ViewAddress))
        {
            return Task.FromResult(Result<CdeViewResponse>.Success(
                CdeViewResponse.Empty("(unspecified)", message: WorkflowMessages.CdeViewAddressEmpty)));
        }

        if (_orderedConnectors.Length == 0)
        {
            return NullCdeViewProvider.Instance.QueryViewAsync(request, cancellationToken);
        }

        var (schemeConnector, strippedAddress) = ParseUriPrefix(request.ViewAddress);
        var effectiveRequest = schemeConnector is not null
            ? request with { ViewAddress = strippedAddress, Connector = schemeConnector }
            : request;

        // 1. Explicit connector (URI scheme prefix or request.Connector)
        var requestedConnector = !string.IsNullOrWhiteSpace(effectiveRequest.Connector)
            ? effectiveRequest.Connector.Trim()
            : null;

        if (requestedConnector is not null)
        {
            return DispatchToNamedConnectorAsync(requestedConnector, effectiveRequest, cancellationToken);
        }

        // 2. Ops-managed CdeView:ViewRoutes match (longest matching exact or prefix* rule)
        var routedConnector = MatchViewRoute(effectiveRequest.ViewAddress, _options.ViewRoutes);
        if (!string.IsNullOrWhiteSpace(routedConnector))
        {
            return DispatchToNamedConnectorAsync(
                routedConnector,
                effectiveRequest with { Connector = routedConnector },
                cancellationToken);
        }

        // 3. Configured DefaultConnector
        if (!string.IsNullOrWhiteSpace(_options.DefaultConnector))
        {
            var defaultName = _options.DefaultConnector.Trim();
            return DispatchToNamedConnectorAsync(
                defaultName,
                effectiveRequest with { Connector = defaultName },
                cancellationToken);
        }

        // 4. Priority-ordered CanHandle fallback
        var matched = _orderedConnectors.FirstOrDefault(c => c.CanHandle(effectiveRequest));
        if (matched is not null)
        {
            return matched.QueryViewAsync(effectiveRequest, cancellationToken);
        }

        return NullCdeViewProvider.Instance.QueryViewAsync(effectiveRequest, cancellationToken);
    }

    private Task<Result<CdeViewResponse>> DispatchToNamedConnectorAsync(
        string connectorName,
        CdeViewQueryRequest request,
        CancellationToken cancellationToken)
    {
        if (_connectorsByName.TryGetValue(connectorName, out var connector))
        {
            return connector.QueryViewAsync(request, cancellationToken);
        }

        return Task.FromResult(Result<CdeViewResponse>.Success(
            CdeViewResponse.Unconfigured(
                request.ViewAddress,
                message: $"CDE view connector '{connectorName}' is not registered.")));
    }

    internal static string? MatchViewRoute(
        string viewAddress,
        IReadOnlyDictionary<string, string>? routes)
    {
        if (routes is not { Count: > 0 } || string.IsNullOrWhiteSpace(viewAddress))
        {
            return null;
        }

        var trimmedAddress = viewAddress.Trim();

        // Exact match wins immediately
        if (routes.TryGetValue(trimmedAddress, out var exact) && !string.IsNullOrWhiteSpace(exact))
        {
            return exact.Trim();
        }

        string? bestConnector = null;
        var bestPrefixLength = -1;

        foreach (var (pattern, connector) in routes)
        {
            if (string.IsNullOrWhiteSpace(pattern) || string.IsNullOrWhiteSpace(connector))
            {
                continue;
            }

            var trimmedPattern = pattern.Trim();
            if (string.Equals(trimmedPattern, trimmedAddress, StringComparison.OrdinalIgnoreCase))
            {
                return connector.Trim();
            }

            if (trimmedPattern.EndsWith('*'))
            {
                var prefix = trimmedPattern[..^1];
                if (trimmedAddress.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    prefix.Length > bestPrefixLength)
                {
                    bestPrefixLength = prefix.Length;
                    bestConnector = connector.Trim();
                }
            }
        }

        return bestConnector;
    }

    private static (string? Scheme, string StrippedAddress) ParseUriPrefix(string viewAddress)
    {
        var trimmed = viewAddress.Trim();
        var sep = trimmed.IndexOf("://", StringComparison.Ordinal);
        if (sep <= 0)
        {
            return (null, trimmed);
        }

        var scheme = trimmed[..sep].Trim();
        var remainder = trimmed[(sep + 3)..].Trim();
        return string.IsNullOrWhiteSpace(scheme)
            ? (null, trimmed)
            : (scheme, remainder);
    }
}
