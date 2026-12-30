using EstateDataCollection.Common.Markers;

namespace EstateDataCollection.Common.Web.Models.Options;

/// <summary>
/// Application-layer fixed-window rate limiting settings protecting both Public and Admin hosts
/// against burst abuse, SAS-minting floods, and anonymous docs scraping.
/// </summary>
public sealed class RateLimitingOptions : IOption<RateLimitingOptions>
{
    public static string SectionName => "Security:RateLimiting";

    public bool Enabled { get; init; } = true;

    /// <summary>
    /// Sliding/fixed window duration in seconds. Clamped to [1, 3600].
    /// </summary>
    public int WindowSeconds { get; init; } = 60;

    /// <summary>
    /// General per-partition permit limit per window.
    /// </summary>
    public int GeneralPermitLimit { get; init; } = 300;

    /// <summary>
    /// Stricter per-partition limit for resource-creating write endpoints (submission creation &amp; file SAS init).
    /// </summary>
    public int WriteInitPermitLimit { get; init; } = 100;

    /// <summary>
    /// Per-partition limit for anonymous documentation/health/metadata endpoints.
    /// </summary>
    public int AnonymousPermitLimit { get; init; } = 120;

    /// <summary>
    /// Maximum number of tracked rate-limit partitions in memory to prevent memory exhaustion under spoofed-IP floods.
    /// </summary>
    public int MaxTrackedPartitions { get; init; } = 4_096;

    /// <summary>
    /// Optional trusted reverse-proxy IPs or CIDRs allowed to supply <c>X-Forwarded-For</c> / <c>X-Forwarded-Proto</c>.
    /// </summary>
    public string[] TrustedProxyAddresses { get; init; } = [];
}
