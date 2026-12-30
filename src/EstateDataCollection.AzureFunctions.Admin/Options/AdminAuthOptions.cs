using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Security;

namespace EstateDataCollection.AzureFunctions.Admin.Options;

/// <summary>
/// OIDC/JWT validation settings for Entra ID Bearer tokens calling Admin Automation (<c>/api/*</c>) endpoints.
/// </summary>
public sealed class AdminAutomationJwtOptions
{
    public string? Issuer { get; init; }
    public string[] ValidIssuers { get; init; } = [];
    public string? Audience { get; init; }
    public string[] ValidAudiences { get; init; } = [];
    public string? OidcDiscoveryUrl { get; init; }
    public string[] RequiredScopes { get; init; } = [];
    public string[] RequiredRoles { get; init; } = [];
    public int ClockSkewSeconds { get; init; } = 60;
    public bool RequireHttpsMetadata { get; init; } = true;

    public bool HasAnyConfiguration =>
        !string.IsNullOrWhiteSpace(Issuer) ||
        ValidIssuers.Any(i => !string.IsNullOrWhiteSpace(i)) ||
        !string.IsNullOrWhiteSpace(Audience) ||
        ValidAudiences.Any(a => !string.IsNullOrWhiteSpace(a)) ||
        !string.IsNullOrWhiteSpace(OidcDiscoveryUrl);
}

public sealed class AdminAuthOptions : IOption<AdminAuthOptions>
{
    public const string DefaultLoginPath = "/.auth/login/aad";
    public const string DefaultLogoutPath = "/.auth/logout";

    private AdminAuthMode? _mode;
    private bool? _enabled;

    public static string SectionName => "Security:AdminAuth";

    /// <summary>
    /// Keep the Function App host deployable and trigger-syncable even when auth settings are not yet provisioned;
    /// invalid configuration is logged on startup and enforced fail-closed (HTTP 503) at runtime on protected routes.
    /// </summary>
    public static bool ValidateOnStart => false;

    /// <summary>
    /// Authentication mode enforced by the Admin Functions host.
    /// Defaults to <see cref="AdminAuthMode.Disabled"/> in local Development/Testing;
    /// non-Development/Testing environments fail closed at runtime (HTTP 503) unless
    /// <see cref="AdminAuthMode.EasyAuth"/> and valid tenant/platform/JWT guards are configured.
    /// </summary>
    public AdminAuthMode Mode
    {
        get
        {
            if (_mode.HasValue)
            {
                return _mode.Value;
            }

            return _enabled == true
                ? AdminAuthMode.EasyAuth
                : AdminAuthMode.Disabled;
        }
        init => _mode = value;
    }

    /// <summary>
    /// Legacy boolean toggle retained for backwards-compatible config and tests.
    /// Setting <c>Enabled = true</c> without specifying <see cref="Mode"/> resolves to
    /// <see cref="AdminAuthMode.EasyAuth"/>.
    /// </summary>
    public bool Enabled
    {
        get => _enabled ?? (_mode.HasValue && _mode.Value != AdminAuthMode.Disabled);
        init => _enabled = value;
    }

    internal bool HasConflictingLegacyToggle =>
        _mode == AdminAuthMode.Disabled && _enabled == true;

    /// <summary>
    /// Allowed Microsoft Entra ID tenant IDs (`tid` claim).
    /// Non-Development/Testing environments require at least one tenant ID.
    /// </summary>
    public string[] AllowedTenantIds { get; init; } = [];

    /// <summary>
    /// Requires <c>WEBSITE_AUTH_ENABLED=True</c> in non-Development/Testing environments and before trusting
    /// Easy Auth forwarded headers (`X-MS-CLIENT-PRINCIPAL`). Must remain true in hosted environments.
    /// </summary>
    public bool RequirePlatformEasyAuthEnvVar { get; init; } = true;

    /// <summary>
    /// Development/Testing-only escape hatch allowing synthetic `X-MS-CLIENT-PRINCIPAL` headers when
    /// `WEBSITE_AUTH_ENABLED` is not active. Forbidden in non-Development/Testing environments.
    /// </summary>
    public bool AllowSyntheticEasyAuthHeaders { get; init; }

    /// <summary>
    /// Enforces Same-Origin (`Origin` / `Referer` / `Sec-Fetch-Site`) CSRF checks on state-changing
    /// `/manage/*` UI requests when authentication is enabled. Must remain true in hosted environments.
    /// </summary>
    public bool EnforceUiSameOriginCsrf { get; init; } = true;

    /// <summary>
    /// Enforces cryptographic double-submit anti-forgery tokens (<c>__RequestVerificationToken</c>)
    /// on all state-changing <c>/manage/*</c> POST requests even when no CSRF cookie was previously issued.
    /// When false, anti-forgery tokens are still strictly validated whenever a CSRF cookie or token is present.
    /// </summary>
    public bool EnforceAntiForgeryToken { get; init; }

    /// <summary>
    /// Optional shared secret used to derive the HMAC key for stateless Admin anti-forgery tokens
    /// across scaled-out Flex Consumption instances. Falls back to a per-process CSPRNG key when unset.
    /// </summary>
    public string? AntiForgeryKey { get; init; }

    /// <summary>
    /// Optional list of trusted reverse-proxy IP addresses or CIDR ranges allowed to assert
    /// <c>X-Forwarded-Proto</c> / <c>X-Forwarded-For</c>. When configured, spoofed forwarded headers
    /// from any non-matching remote IP are ignored.
    /// </summary>
    public string[] TrustedProxyAddresses { get; init; } = [];

    /// <summary>
    /// Microsoft Entra ID OIDC/JWT validation configuration for `/api/*` Automation endpoints.
    /// Required in non-Development/Testing environments.
    /// </summary>
    public AdminAutomationJwtOptions? AutomationJwt { get; init; }

    /// <summary>
    /// Maps logical role keys declared in <see cref="RequireRolesAttribute"/> (e.g. <c>Operator</c>,
    /// <c>Automation</c>) to one or more Entra ID App Role names or Security Group GUIDs (comma/semicolon-separated).
    /// Empty or whitespace mappings fail closed and deny access rather than allowing any authenticated user.
    /// Any unmapped role name in <see cref="RequireRolesAttribute"/> is matched verbatim against Entra claims.
    /// </summary>
    public Dictionary<string, string> RoleMappings { get; init; } = new(StringComparer.OrdinalIgnoreCase)
    {
        [AdminRoleKeys.Operator] = "Edc.Admin.Operator",
        [AdminRoleKeys.Automation] = "Edc.Admin.Automation"
    };

    /// <summary>
    /// App Service Easy Auth login callback entry point used for browser redirects on interactive GET/HEAD requests.
    /// </summary>
    public string LoginPath { get; init; } = DefaultLoginPath;

    /// <summary>
    /// App Service Easy Auth logout entry point used for Sign out links in the Admin UI.
    /// </summary>
    public string LogoutPath { get; init; } = DefaultLogoutPath;

    public string BuildLoginUrl(string? postLoginRedirectUri = null)
    {
        var loginBase = string.IsNullOrWhiteSpace(LoginPath)
            ? DefaultLoginPath
            : LoginPath.Trim().TrimEnd('/');

        return string.IsNullOrWhiteSpace(postLoginRedirectUri)
            ? loginBase
            : $"{loginBase}?post_login_redirect_uri={Uri.EscapeDataString(postLoginRedirectUri)}";
    }

    public string BuildLogoutUrl(string? postLogoutRedirectUri = null)
    {
        var logoutBase = string.IsNullOrWhiteSpace(LogoutPath)
            ? DefaultLogoutPath
            : LogoutPath.Trim().TrimEnd('/');

        var target = string.IsNullOrWhiteSpace(postLogoutRedirectUri)
            ? AppRoutes.AdminUi.SignedOut
            : postLogoutRedirectUri;

        return $"{logoutBase}?post_logout_redirect_uri={Uri.EscapeDataString(target)}";
    }

    public (bool AllowAnyAuthenticated, IReadOnlyList<string> AcceptedRoles) ResolveAcceptedRoles(string roleOrKey)
    {
        if (string.IsNullOrWhiteSpace(roleOrKey))
        {
            return (false, []);
        }

        var trimmed = roleOrKey.Trim();
        if (RoleMappings.TryGetValue(trimmed, out var mappedValue))
        {
            if (string.IsNullOrWhiteSpace(mappedValue))
            {
                // Fail closed: empty/unset role mapping must never grant access to all tenant users.
                return (false, []);
            }

            var split = mappedValue
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return (false, split);
        }

        return (false, [trimmed]);
    }
}
