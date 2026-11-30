using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Public.Options;

/// <summary>
/// Runtime fail-closed validator for <see cref="PublicAuthOptions"/>.
/// Evaluated at startup for diagnostic logging (non-crashing) and enforced on protected requests at runtime.
/// </summary>
public sealed class PublicAuthOptionsValidator(
    IHostEnvironment? hostEnvironment = null
) : IValidateOptions<PublicAuthOptions>, IRuntimeOptionsValidator<PublicAuthOptions>
{
    public bool TryValidate(PublicAuthOptions options, out IReadOnlyList<string> failures)
    {
        var result = Validate(name: null, options);
        if (result.Failed)
        {
            failures = result.Failures?.ToArray()
                       ?? [result.FailureMessage ?? "Public authentication configuration is invalid."];
            return false;
        }

        failures = [];
        return true;
    }

    public ValidateOptionsResult Validate(string? name, PublicAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        var isLocal = hostEnvironment is not null &&
                      (hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Testing"));

        if (!Enum.IsDefined(options.Mode))
        {
            errors.Add($"Security:PublicAuth:Mode '{options.Mode}' is not a valid PublicAuthMode value.");
        }

        if (options.HasConflictingLegacyToggle)
        {
            errors.Add("Security:PublicAuth:Mode cannot be Disabled while Enabled is true.");
        }

        if (options.ClockSkewSeconds is < 0 or > 600)
        {
            errors.Add("Security:PublicAuth:ClockSkewSeconds must be between 0 and 600.");
        }

        if (!isLocal)
        {
            if (options.Mode == PublicAuthMode.Disabled)
            {
                errors.Add(
                    $"Security:PublicAuth:Mode cannot be Disabled in environment '{hostEnvironment?.EnvironmentName ?? "Unknown"}'. " +
                    "Configure SubscriptionKeyOrOAuth2, GatewaySubscriptionKey, OAuth2, or OAuth2AndSubscriptionKey.");
            }

            if (!options.RequireActorOnAuthenticatedRoutes)
            {
                errors.Add("Security:PublicAuth:RequireActorOnAuthenticatedRoutes cannot be false in non-Development/Testing environments.");
            }

            if (options.AllowSubscriptionKeyQueryParam == true)
            {
                errors.Add("Security:PublicAuth:AllowSubscriptionKeyQueryParam cannot be true in non-Development/Testing environments.");
            }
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
            if (!isLocal && !options.RequireHttpsMetadata)
            {
                errors.Add("Security:PublicAuth:RequireHttpsMetadata cannot be false in non-Development/Testing environments.");
            }

            var issuers = new List<string>();
            if (!string.IsNullOrWhiteSpace(options.Issuer))
            {
                issuers.Add(options.Issuer.Trim());
            }

            issuers.AddRange(options.ValidIssuers.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()));

            if (issuers.Count == 0)
            {
                errors.Add("Security:PublicAuth:Issuer (or ValidIssuers) is required when OAuth 2.0 is enabled.");
            }
            else if (!isLocal && issuers.Any(IsMultiTenantEntraIssuer))
            {
                errors.Add("Security:PublicAuth:Issuer must reference a specific tenant rather than '/common', '/organizations', or '/consumers'.");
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

    private static bool IsMultiTenantEntraIssuer(string issuer)
    {
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var path = uri.AbsolutePath.Trim('/');
        var firstSegment = path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.Equals(firstSegment, "common", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(firstSegment, "organizations", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(firstSegment, "consumers", StringComparison.OrdinalIgnoreCase);
    }
}
