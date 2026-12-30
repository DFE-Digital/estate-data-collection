using System.Collections.Concurrent;
using EstateDataCollection.Common.Web.Security.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace EstateDataCollection.Common.Web.Security;

/// <summary>
/// Caches <see cref="IConfigurationManager{OpenIdConnectConfiguration}"/> instances per
/// <c>(discoveryUrl, requireHttpsMetadata)</c> pair so OIDC metadata and JWKS keys are reused safely across requests.
/// </summary>
public sealed class OidcConfigurationManagerProvider : IOidcConfigurationManagerProvider, IDisposable
{
    private static readonly HttpClient SharedHttpClient = new(
        new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private readonly HttpClient? _customHttpClient;
    private readonly TimeSpan _refreshInterval;
    private readonly ConcurrentDictionary<(string DiscoveryUrl, bool RequireHttps), IConfigurationManager<OpenIdConnectConfiguration>> _managers = new();

    [ActivatorUtilitiesConstructor]
    public OidcConfigurationManagerProvider()
    {
        _refreshInterval = TimeSpan.FromMinutes(1);
    }

    public OidcConfigurationManagerProvider(HttpMessageHandler httpMessageHandler, TimeSpan? refreshInterval = null)
    {
        ArgumentNullException.ThrowIfNull(httpMessageHandler);
        _customHttpClient = new HttpClient(httpMessageHandler, disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        _refreshInterval = refreshInterval ?? TimeSpan.FromSeconds(1);
    }

    public IConfigurationManager<OpenIdConnectConfiguration> GetManager(
        string discoveryUrl,
        bool requireHttpsMetadata)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(discoveryUrl);

        var normalizedUrl = discoveryUrl.Trim();
        return _managers.GetOrAdd((normalizedUrl, requireHttpsMetadata), key =>
        {
            var client = _customHttpClient ?? SharedHttpClient;
            var retriever = new HttpDocumentRetriever(client)
            {
                RequireHttps = key.RequireHttps
            };

            return new ConfigurationManager<OpenIdConnectConfiguration>(
                key.DiscoveryUrl,
                new OpenIdConnectConfigurationRetriever(),
                retriever)
            {
                AutomaticRefreshInterval = TimeSpan.FromHours(12),
                RefreshInterval = _refreshInterval
            };
        });
    }

    public void Dispose()
    {
        _customHttpClient?.Dispose();
    }
}
