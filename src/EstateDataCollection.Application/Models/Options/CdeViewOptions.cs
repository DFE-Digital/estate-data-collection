using System.ComponentModel.DataAnnotations;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Domain.Cde;

namespace EstateDataCollection.Application.Models.Options;

/// <summary>
/// Strongly-typed configuration for Common Data Environment (CDE) view providers and enrichment limits (ADR 0007, ADR 0030).
/// </summary>
public sealed class CdeViewOptions : IOption<CdeViewOptions>
{
    public static string SectionName => "CdeView";

    /// <summary>
    /// Selects which <c>ICdeViewProvider</c> implementation is active in this host.
    /// Defaults to <see cref="CdeViewProviderKind.Null"/> for graceful failover when no CDE backend is configured.
    /// </summary>
    [EnumDataType(typeof(CdeViewProviderKind))]
    public CdeViewProviderKind Provider { get; init; } = CdeViewProviderKind.Null;

    /// <summary>
    /// Blob Storage container name storing static tabular view files when <see cref="Provider"/> is
    /// <see cref="CdeViewProviderKind.BlobStatic"/>.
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
}
