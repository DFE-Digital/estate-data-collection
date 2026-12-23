namespace EstateDataCollection.Application.Security.Targets;

/// <summary>
/// Base descriptor returned by an <c>IGuardedRequest</c> declaring which target resource
/// should be loaded and authorised before use-case execution.
/// </summary>
public abstract record SecurityGuardTarget
{
    private readonly string? _contractGroup;

    /// <summary>
    /// Optional contract group / route cluster associated with the target
    /// (e.g. <c>submission</c>, <c>batch</c>, <c>tqm-results</c>).
    /// When supplied on a session target, guards verify that the loaded session belongs to this cluster.
    /// </summary>
    public string? ContractGroup
    {
        get => _contractGroup;
        init => _contractGroup = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
