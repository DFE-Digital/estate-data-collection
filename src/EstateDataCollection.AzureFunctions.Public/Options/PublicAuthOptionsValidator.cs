using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Public.Options;

/// <summary>
/// Fail-closed startup validator for <see cref="PublicAuthOptions"/>.
/// </summary>
public sealed class PublicAuthOptionsValidator(
    IHostEnvironment? hostEnvironment = null
) : IValidateOptions<PublicAuthOptions>
{
    public ValidateOptionsResult Validate(string? name, PublicAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        var isLocal = hostEnvironment is not null &&
                      (hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Testing"));

        if (options.HasConflictingLegacyToggle)
        {
            errors.Add("Security:PublicAuth:Mode cannot be Disabled while Enabled is true.");
        }

        if (options.ClockSkewSeconds is < 0 or > 600)
        {
            errors.Add("Security:PublicAuth:ClockSkewSeconds must be between 0 and 600.");
        }

        if (!isLocal && options.Mode == PublicAuthMode.Disabled)
        {
            errors.Add(
                $"Security:PublicAuth:Mode cannot be Disabled in environment '{hostEnvironment?.EnvironmentName ?? "Unknown"}'. " +
                "Configure SubscriptionKeyOrOAuth2, GatewaySubscriptionKey, OAuth2, or OAuth2AndSubscriptionKey.");
        }

        if (options.Mode == PublicAuthMode.OAuth2 && options.TrustGatewayIdentityHeaders == true)
        {
            errors.Add("Security:PublicAuth:TrustGatewayIdentityHeaders cannot be true when Mode is OAuth2.");
        }

        var requiresOAuthConfig = options.Mode is
            PublicAuthMode.OAuth2 or
            PublicAuthMode.SubscriptionKeyOrOAuth2 or
            PublicAuthMode.OAuth2AndSubscriptionKey;

        if (requiresOAuthConfig)
        {
            var hasIssuer = !string.IsNullOrWhiteSpace(options.Issuer) ||
                            options.ValidIssuers.Any(i => !string.IsNullOrWhiteSpace(i));
            if (!hasIssuer)
            {
                errors.Add("Security:PublicAuth:Issuer (or ValidIssuers) is required when OAuth 2.0 is enabled.");
            }

            var hasAudience = !string.IsNullOrWhiteSpace(options.Audience) ||
                              options.ValidAudiences.Any(a => !string.IsNullOrWhiteSpace(a));
            if (!hasAudience)
            {
                errors.Add("Security:PublicAuth:Audience (or ValidAudiences) is required when OAuth 2.0 is enabled.");
            }

            if (string.IsNullOrWhiteSpace(options.OidcDiscoveryUrl))
            {
                errors.Add("Security:PublicAuth:OidcDiscoveryUrl is required when OAuth 2.0 is enabled.");
            }
            else if (!Uri.TryCreate(options.OidcDiscoveryUrl.Trim(), UriKind.Absolute, out var discoveryUri) ||
                     (discoveryUri.Scheme != Uri.UriSchemeHttps && discoveryUri.Scheme != Uri.UriSchemeHttp))
            {
                errors.Add("Security:PublicAuth:OidcDiscoveryUrl must be a valid HTTP/HTTPS absolute URI.");
            }
            else if ((!isLocal || options.RequireHttpsMetadata) &&
                     !string.Equals(discoveryUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("Security:PublicAuth:OidcDiscoveryUrl must use HTTPS.");
            }
        }

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }
}
