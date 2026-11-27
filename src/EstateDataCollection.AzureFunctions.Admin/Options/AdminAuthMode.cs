namespace EstateDataCollection.AzureFunctions.Admin.Options;

/// <summary>
/// Supported authentication modes for the Admin Functions host.
/// </summary>
public enum AdminAuthMode
{
    /// <summary>
    /// Disables worker-level authentication enforcement. Permitted only in Development and Testing environments.
    /// </summary>
    Disabled = 0,

    /// <summary>
    /// Enforces hardened Microsoft Entra ID Easy Auth (for UI) and tenant/role validation.
    /// </summary>
    EasyAuth = 1
}
