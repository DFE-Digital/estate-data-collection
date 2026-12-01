using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Admin.Options;

/// <summary>
/// Runtime fail-closed validator for <see cref="AdminAuthOptions"/>.
/// Evaluated at startup for diagnostic logging (non-crashing) and enforced on protected requests at runtime.
/// </summary>
public sealed class AdminAuthOptionsValidator(
    IHostEnvironment? hostEnvironment = null,
    IConfiguration? configuration = null
) : IValidateOptions<AdminAuthOptions>, IRuntimeOptionsValidator<AdminAuthOptions>
{
    public bool TryValidate(AdminAuthOptions options, out IReadOnlyList<string> failures)
    {
        var result = Validate(name: null, options);
        if (result.Failed)
        {
            failures = result.Failures?.ToArray()
                       ?? [result.FailureMessage ?? "Admin authentication configuration is invalid."];
            return false;
        }

        failures = [];
        return true;
    }

    public ValidateOptionsResult Validate(string? name, AdminAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        var isLocal = hostEnvironment is not null &&
                      (hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Testing"));

        if (!Enum.IsDefined(options.Mode))
        {
            errors.Add($"Security:AdminAuth:Mode '{options.Mode}' is not a valid AdminAuthMode value.");
        }

        if (options.HasConflictingLegacyToggle)
        {
            errors.Add("Security:AdminAuth:Mode cannot be Disabled while Enabled is true.");
        }

        if (!isLocal)
        {
            if (options.Mode == AdminAuthMode.Disabled)
            {
                errors.Add(
                    $"Security:AdminAuth:Mode cannot be Disabled in environment '{hostEnvironment?.EnvironmentName ?? "Unknown"}'.");
            }

            if (options.AllowSyntheticEasyAuthHeaders)
            {
                errors.Add(
                    "Security:AdminAuth:AllowSyntheticEasyAuthHeaders cannot be true in non-Development/Testing environments.");
            }

            if (!options.RequirePlatformEasyAuthEnvVar)
            {
                errors.Add(
                    "Security:AdminAuth:RequirePlatformEasyAuthEnvVar cannot be false in non-Development/Testing environments.");
            }

            if (!options.EnforceUiSameOriginCsrf)
            {
                errors.Add(
                    "Security:AdminAuth:EnforceUiSameOriginCsrf cannot be false in non-Development/Testing environments.");
            }

            var hasAllowedTenant = options.AllowedTenantIds.Any(t => !string.IsNullOrWhiteSpace(t));
            if (!hasAllowedTenant)
            {
                errors.Add("Security:AdminAuth:AllowedTenantIds must specify at least one Microsoft Entra ID tenant ID.");
            }

            ValidateRoleMapping(options, AdminRoleKeys.Operator, errors);
            ValidateRoleMapping(options, AdminRoleKeys.Automation, errors);

            if (options.Mode == AdminAuthMode.EasyAuth && options.RequirePlatformEasyAuthEnvVar)
            {
                var easyAuthEnabled = configuration?["WEBSITE_AUTH_ENABLED"];
                if (!string.Equals(easyAuthEnabled, "True", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(
                        "WEBSITE_AUTH_ENABLED must be set to 'True' in non-Development/Testing environments when AdminAuth Mode is EasyAuth.");
                }
            }

            ValidateAutomationJwt(options.AutomationJwt, isLocal: false, errors);
        }
        else if (options.AutomationJwt is { HasAnyConfiguration: true })
        {
            ValidateAutomationJwt(options.AutomationJwt, isLocal: true, errors);
        }

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }

    private static void ValidateRoleMapping(AdminAuthOptions options, string roleKey, List<string> errors)
    {
        var (_, acceptedRoles) = options.ResolveAcceptedRoles(roleKey);
        if (acceptedRoles.Count == 0)
        {
            errors.Add(
                $"Security:AdminAuth:RoleMappings:{roleKey} must map to at least one Entra ID App Role or Security Group GUID.");
        }
    }

    private static void ValidateAutomationJwt(
        AdminAutomationJwtOptions? jwt,
        bool isLocal,
        List<string> errors)
    {
        if (jwt is null)
        {
            errors.Add("Security:AdminAuth:AutomationJwt must be configured in non-Development/Testing environments for /api/* Bearer JWT validation.");
            return;
        }

        if (jwt.ClockSkewSeconds is < 0 or > 600)
        {
            errors.Add("Security:AdminAuth:AutomationJwt:ClockSkewSeconds must be between 0 and 600.");
        }

        if (!isLocal && !jwt.RequireHttpsMetadata)
        {
            errors.Add("Security:AdminAuth:AutomationJwt:RequireHttpsMetadata cannot be false in non-Development/Testing environments.");
        }

        var issuers = new List<string>();
        if (!string.IsNullOrWhiteSpace(jwt.Issuer))
        {
            issuers.Add(jwt.Issuer.Trim());
        }

        issuers.AddRange(jwt.ValidIssuers.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()));

        if (issuers.Count == 0)
        {
            errors.Add("Security:AdminAuth:AutomationJwt:Issuer (or ValidIssuers) is required.");
        }
        else if (!isLocal && issuers.Any(IsMultiTenantEntraIssuer))
        {
            errors.Add("Security:AdminAuth:AutomationJwt:Issuer must reference a specific tenant rather than '/common', '/organizations', or '/consumers'.");
        }

        var hasAudience = !string.IsNullOrWhiteSpace(jwt.Audience) ||
                          jwt.ValidAudiences.Any(a => !string.IsNullOrWhiteSpace(a));
        if (!hasAudience)
        {
            errors.Add("Security:AdminAuth:AutomationJwt:Audience (or ValidAudiences) is required.");
        }

        if (string.IsNullOrWhiteSpace(jwt.OidcDiscoveryUrl))
        {
            errors.Add("Security:AdminAuth:AutomationJwt:OidcDiscoveryUrl is required.");
        }
        else if (!Uri.TryCreate(jwt.OidcDiscoveryUrl.Trim(), UriKind.Absolute, out var discoveryUri) ||
                 (discoveryUri.Scheme != Uri.UriSchemeHttps && discoveryUri.Scheme != Uri.UriSchemeHttp))
        {
            errors.Add("Security:AdminAuth:AutomationJwt:OidcDiscoveryUrl must be a valid HTTP/HTTPS absolute URI.");
        }
        else if ((!isLocal || jwt.RequireHttpsMetadata) &&
                 !string.Equals(discoveryUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Security:AdminAuth:AutomationJwt:OidcDiscoveryUrl must use HTTPS.");
        }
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
