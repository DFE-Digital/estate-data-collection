using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.AzureFunctions.Admin.Options;

/// <summary>
/// Fail-closed startup validator for <see cref="AdminAuthOptions"/>.
/// </summary>
public sealed class AdminAuthOptionsValidator(
    IHostEnvironment? hostEnvironment = null,
    IConfiguration? configuration = null
) : IValidateOptions<AdminAuthOptions>
{
    public ValidateOptionsResult Validate(string? name, AdminAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        var isLocal = hostEnvironment is not null &&
                      (hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Testing"));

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

            var hasAllowedTenant = options.AllowedTenantIds.Any(t => !string.IsNullOrWhiteSpace(t));
            if (!hasAllowedTenant)
            {
                errors.Add("Security:AdminAuth:AllowedTenantIds must specify at least one Microsoft Entra ID tenant ID.");
            }

            if (options.Mode == AdminAuthMode.EasyAuth && options.RequirePlatformEasyAuthEnvVar)
            {
                var easyAuthEnabled = configuration?["WEBSITE_AUTH_ENABLED"];
                if (!string.Equals(easyAuthEnabled, "True", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(
                        "WEBSITE_AUTH_ENABLED must be set to 'True' in non-Development/Testing environments when AdminAuth Mode is EasyAuth.");
                }
            }
        }

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }
}
