using EstateDataCollection.Domain.Cde;

namespace EstateDataCollection.Application.Models.Cde;

/// <summary>
/// Declarative specification of a CDE view query configured under
/// <c>workflow.steps.cde-view-enrichment.settings.views</c>.
/// </summary>
public sealed record CdeViewQuerySpec
{
    /// <summary>
    /// Logical alias under which the loaded dataset is exposed (e.g. <c>ambient.cde.&lt;Alias&gt;</c>).
    /// </summary>
    public required string Alias { get; init; }

    /// <summary>
    /// Medallion-agnostic view or static table address (e.g. <c>cde.gold.estate_sites</c> or <c>static/estate_sites</c>).
    /// </summary>
    public required string ViewAddress { get; init; }

    /// <summary>
    /// Optional explicit <c>ICdeViewConnector</c> name (e.g. <c>blob-static</c>) overriding default view routing.
    /// When omitted, connector selection is controlled via <c>CdeView:ViewRoutes</c> or <c>CdeView:DefaultConnector</c>.
    /// </summary>
    public string? Connector { get; init; }

    /// <summary>
    /// Optional column filter predicates where values may be literal strings or context/payload tokens
    /// such as <c>$identifier.value</c>, <c>$identifier.type</c>, or <c>$.school.urn</c>.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Filters { get; init; }

    /// <summary>
    /// Optional source-column to output-field mapping. When omitted or empty, columns pass through 1:1.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Mapping { get; init; }

    /// <summary>
    /// Optional cache duration override in seconds for this view query.
    /// </summary>
    public int? CacheSeconds { get; init; }

    /// <summary>
    /// Controls workflow behaviour when the provider is unconfigured or the view is unavailable.
    /// Defaults to <see cref="CdeViewUnavailablePolicy.Skip"/>.
    /// </summary>
    public CdeViewUnavailablePolicy OnUnavailable { get; init; } = CdeViewUnavailablePolicy.Skip;
}
