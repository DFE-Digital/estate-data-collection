using EstateDataCollection.Domain.Cde;

namespace EstateDataCollection.Application.Models.Options;

/// <summary>
/// Default view and column mapping settings for <c>IdentifierAccessCheckWorkflowStep</c>.
/// </summary>
public sealed class IdentifierAccessCheckOptions
{
    /// <summary>
    /// CDE view or hosted CSV address (e.g. <c>so-allocations</c> or <c>cde.gold.so_allocations</c>).
    /// </summary>
    public string? ViewAddress { get; init; }

    /// <summary>
    /// Optional explicit <c>ICdeViewConnector</c> name (e.g. <c>blob-static</c>).
    /// </summary>
    public string? Connector { get; init; }

    /// <summary>
    /// Column name containing the establishment / submission identifier (e.g. <c>urn</c>). Defaults to <c>urn</c>.
    /// </summary>
    public string IdentifierColumn { get; init; } = "urn";

    /// <summary>
    /// Column name containing the canonical owner organisation key (e.g. <c>org_key</c>). Defaults to <c>org_key</c>.
    /// </summary>
    public string ActorOrgColumn { get; init; } = "org_key";

    /// <summary>
    /// Optional column name containing the identifier type (e.g. <c>identifier_type</c>).
    /// </summary>
    public string? IdentifierTypeColumn { get; init; }

    /// <summary>
    /// Optional additional static or template column filter predicates (e.g. <c>{ "active": "true" }</c>).
    /// </summary>
    public Dictionary<string, string>? Filters { get; init; }

    /// <summary>
    /// Optional cache duration override in seconds.
    /// </summary>
    public int? CacheSeconds { get; init; }

    /// <summary>
    /// Fail-closed posture when the configured access view is unavailable or unconfigured.
    /// Defaults to <see cref="CdeViewUnavailablePolicy.Fail"/>.
    /// </summary>
    public CdeViewUnavailablePolicy OnUnavailable { get; init; } = CdeViewUnavailablePolicy.Fail;
}