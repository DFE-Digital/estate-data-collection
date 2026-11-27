using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Security;

namespace EstateDataCollection.AzureFunctions.Admin.Options;

public sealed class AdminAuthOptions : IOption<AdminAuthOptions>
{
    private AdminAuthMode? _mode;
    private bool? _enabled;

    public static string SectionName => "Security:AdminAuth";

    /// <summary>
    /// Authentication mode enforced by the Admin Functions host.
    /// Defaults to <see cref="AdminAuthMode.Disabled"/> in local Development/Testing;
    /// non-Development/Testing environments fail startup unless <see cref="AdminAuthMode.EasyAuth"/>
    /// and valid tenant/platform guards are configured.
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
    /// Easy Auth forwarded headers (`X-MS-CLIENT-PRINCIPAL`). Defaults to true.
    /// </summary>
    public bool RequirePlatformEasyAuthEnvVar { get; init; } = true;

    /// <summary>
    /// Development/Testing-only escape hatch allowing synthetic `X-MS-CLIENT-PRINCIPAL` headers when
    /// `WEBSITE_AUTH_ENABLED` is not active. Forbidden in non-Development/Testing environments.
    /// </summary>
    public bool AllowSyntheticEasyAuthHeaders { get; init; }

    /// <summary>
    /// Maps logical role keys declared in <see cref="RequireRolesAttribute"/> (e.g. <c>Operator</c>,
    /// <c>Automation</c>) to one or more Entra ID App Role names or Security Group GUIDs (comma/semicolon-separated).
    /// Setting a mapping value to an empty string allows any authenticated Entra ID user for that key.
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
    public string LoginPath { get; init; } = "/.auth/login/aad";

    public (bool AllowAnyAuthenticated, IReadOnlyList<string> AcceptedRoles) ResolveAcceptedRoles(string roleOrKey)
    {
        if (string.IsNullOrWhiteSpace(roleOrKey))
        {
            return (true, []);
        }

        var trimmed = roleOrKey.Trim();
        if (RoleMappings.TryGetValue(trimmed, out var mappedValue))
        {
            if (string.IsNullOrWhiteSpace(mappedValue))
            {
                return (true, []);
            }

            var split = mappedValue
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return split.Length == 0
                ? (true, [])
                : (false, split);
        }

        return (false, [trimmed]);
    }
}
