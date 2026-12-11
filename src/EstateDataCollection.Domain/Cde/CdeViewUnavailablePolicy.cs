namespace EstateDataCollection.Domain.Cde;

/// <summary>
/// Behaviour when a declared CDE view cannot be queried (provider unconfigured or backend unavailable).
/// </summary>
public enum CdeViewUnavailablePolicy
{
    Skip,
    Warn,
    Fail
}
