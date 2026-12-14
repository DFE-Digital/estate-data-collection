using EstateDataCollection.AzureFunctions.Admin.Options;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Web.Security;
using EstateDataCollection.Common.Web.Security.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Admin.Security;

/// <summary>
/// Enforces Microsoft Entra ID Bearer JWT validation strictly on Admin Automation API routes (<c>/api/*</c>)
/// when <see cref="AdminAuthOptions.Mode"/> is enabled. Browser UI routes (<c>/manage/*</c>) continue to use
/// App Service Easy Auth (<c>X-MS-CLIENT-PRINCIPAL</c>) and skip Bearer JWT validation here.
/// </summary>
public sealed class AdminJwtAuthPolicy(
    IOptions<AdminAuthOptions> options,
    IRuntimeOptionsValidator<AdminAuthOptions>? optionsValidator = null
) : IJwtAuthPolicy
{
    public JwtAuthPolicyDecision Evaluate(HttpContext httpContext, EndpointAuthMetadata metadata)
    {
        var authOptions = options.Value;
        if (optionsValidator is not null && !optionsValidator.TryValidate(authOptions, out _))
        {
            // Defer to AdminAuthMiddleware so protected routes return a uniform 503 Auth.ConfigurationError.
            return JwtAuthPolicyDecision.Skip;
        }

        if (authOptions.Mode == AdminAuthMode.Disabled)
        {
            return JwtAuthPolicyDecision.Skip;
        }

        if (!IsAdminApiPath(httpContext.Request.Path.Value))
        {
            return JwtAuthPolicyDecision.Skip;
        }

        var jwt = authOptions.AutomationJwt ?? new AdminAutomationJwtOptions();
        var validationOptions = new JwtValidationOptions
        {
            Issuer = jwt.Issuer,
            ValidIssuers = jwt.ValidIssuers,
            Audience = jwt.Audience,
            ValidAudiences = jwt.ValidAudiences,
            OidcDiscoveryUrl = jwt.OidcDiscoveryUrl,
            RequiredScopes = jwt.RequiredScopes,
            RequiredRoles = jwt.RequiredRoles,
            AllowedTenantIds = authOptions.AllowedTenantIds,
            ClockSkewSeconds = jwt.ClockSkewSeconds,
            RequireHttpsMetadata = jwt.RequireHttpsMetadata
        };

        // Leave logical [RequireRoles(AdminRoleKeys.Automation)] resolution (App Roles + Entra Group GUIDs)
        // to AdminAuthMiddleware so RoleMappings configuration applies uniformly.
        return new JwtAuthPolicyDecision(
            JwtRequirementMode.Required,
            validationOptions,
            EnforceEndpointRoleAttributes: false);
    }

    public static bool IsAdminApiPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return string.Equals(path, AppRoutes.AdminApi.Root, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith($"{AppRoutes.AdminApi.Root}/", StringComparison.OrdinalIgnoreCase);
    }
}
