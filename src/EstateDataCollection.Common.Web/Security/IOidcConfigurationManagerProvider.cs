using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace EstateDataCollection.Common.Web.Security;

public interface IOidcConfigurationManagerProvider
{
    IConfigurationManager<OpenIdConnectConfiguration> GetManager(
        string discoveryUrl,
        bool requireHttpsMetadata);
}