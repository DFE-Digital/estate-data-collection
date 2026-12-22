using System.ComponentModel.DataAnnotations;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Domain.Cde;

namespace EstateDataCollection.Application.Models.Options;

/// <summary>
/// Strongly-typed configuration for Common Data Environment (CDE) view providers, multi-connector
/// routing, enrichment limits, and default <c>identifier-access-check</c> view settings (ADR 0007, ADR 0030).
/// </summary>
public sealed class CdeViewOptions : IOption<CdeViewOptions>
{
    public static string SectionName => "CdeView";

    /// <summary>
    /// Selects which <c>ICdeViewProvider</c> mode is active in this host (<c>Null</c>, <c>BlobStatic</c>, or <c>Composite</c>).
    /// Defaults to <see cref="CdeViewProviderKind.Null"/> for graceful failover when no CDE backend is configured.
    /// </summary>
    [EnumDataType(typeof(CdeViewProviderKind))]
    public CdeViewProviderKind Provider { get; init; } = CdeViewProviderKind.Null;

    /// <summary>
    /// Optional default connector name used by <c>CompositeCdeViewProvider</c> when a query does not specify
    /// an explicit connector or match a rule in <see cref="ViewRoutes"/> (e.g. <c>blob-static</c>).
    /// </summary>
    public string? DefaultConnector { get; init; }

    /// <summary>
    /// Optional per-view or prefix routing map (<c>viewAddressPattern -&gt; connectorName</c>) used by
    /// <c>CompositeCdeViewProvider</c> (for example <c>"so-allocations": "blob-static"</c>,
    /// <c>"cde.gold.*": "databricks"</c>), decoupling schemas from underlying storage/connector migrations.
    /// </summary>
    public Dictionary<string, string> ViewRoutes { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Blob Storage container name storing static tabular view files when <see cref="Provider"/> is
    /// <see cref="CdeViewProviderKind.BlobStatic"/> or when the <c>blob-static</c> connector is active.
    /// </summary>
    [Required, MinLength(1)]
    public string ContainerName { get; init; } = "cde-views";

    /// <summary>
    /// Optional local filesystem directory searched for static view files during local development or testing.
    /// </summary>
    public string? LocalPath { get; init; }

    /// <summary>
    /// Default cache TTL in seconds for static view resolution. Defaults to 300 seconds.
    /// </summary>
    [Range(0, 86_400)]
    public int DefaultCacheSeconds { get; init; } = 300;

    /// <summary>
    /// Maximum number of rows materialised per CDE view into in-memory quality rule context (<c>ambient.cde.&lt;alias&gt;</c>).
    /// When a view exceeds this limit, materialisation is capped and a structured warning log is emitted.
    /// </summary>
    [Range(1, 1_000_000)]
    public int MaxMaterializedRows { get; init; } = 10_000;

    /// <summary>
    /// Optional platform-level default CDE view configuration for <c>identifier-access-check</c>
    /// (verifying that the authenticated organisation is allocated the extracted submission identifier / URN).
    /// Individual schemas may override the view via <c>validationPolicy.steps["identifier-access-check"].settings</c>.
    /// </summary>
    public IdentifierAccessCheckOptions? IdentifierAccessCheck { get; init; }
}