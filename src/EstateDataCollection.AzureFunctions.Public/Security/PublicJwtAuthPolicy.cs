using EstateDataCollection.AzureFunctions.Public.Options;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Common.Web.Security.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Public.Security;

/// <summary>
/// Maps <see cref="PublicAuthOptions.Mode"/> and OIDC settings to <see cref="JwtAuthPolicyDecision"/>
/// for <see cref="Common.Web.Middleware.JwtAuthMiddleware"/>.
/// </summary>
public sealed class PublicJwtAuthPolicy(
    IOptions<PublicAuthOptions> options,
    IRuntimeOptionsValidator<PublicAuthOptions>? optionsValidator = null
) : IJwtAuthPolicy
{
    public JwtAuthPolicyDecision Evaluate(HttpContext httpContext, EndpointAuthMetadata metadata)
    {
        var authOptions = options.Value;
        if (optionsValidator is not null && !optionsValidator.TryValidate(authOptions, out _))
        {
            // Defer to ActorContextMiddleware so protected routes return a uniform 503 Auth.ConfigurationError.
            return JwtAuthPolicyDecision.Skip;
        }

        var mode = authOptions.Mode switch
        {
            PublicAuthMode.OAuth2 => JwtRequirementMode.Required,
            PublicAuthMode.OAuth2AndSubscriptionKey => JwtRequirementMode.Required,
            PublicAuthMode.SubscriptionKeyOrOAuth2 => JwtRequirementMode.Optional,
            _ => JwtRequirementMode.Disabled
        };

        if (mode == JwtRequirementMode.Disabled)
        {
            return JwtAuthPolicyDecision.Skip;
        }

        var validationOptions = new JwtValidationOptions
        {
            Issuer = authOptions.Issuer,
            ValidIssuers = authOptions.ValidIssuers,
            Audience = authOptions.Audience,
            ValidAudiences = authOptions.ValidAudiences,
            OidcDiscoveryUrl = authOptions.OidcDiscoveryUrl,
            RequiredScopes = authOptions.RequiredScopes,
            RequiredRoles = authOptions.RequiredRoles,
            ClockSkewSeconds = authOptions.ClockSkewSeconds,
            RequireHttpsMetadata = authOptions.RequireHttpsMetadata
        };

        return new JwtAuthPolicyDecision(
            mode,
            validationOptions,
            EnforceEndpointRoleAttributes: true);
    }
}
