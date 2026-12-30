using EstateDataCollection.Common.Markers;

namespace EstateDataCollection.Application.Models.Options;

/// <summary>
/// Configuration governing actor resource authorisation posture across <see cref="Security.Policies.ActorPolicyBase"/>
/// implementations (ADR 0034).
/// </summary>
public sealed class ActorPolicyOptions : IOption<ActorPolicyOptions>
{
    public static string SectionName => "Security:ActorPolicy";

    /// <summary>
    /// Controls whether legacy submissions that have no recorded <c>OwnerOrgKey</c> remain accessible
    /// to authenticated organisations. Defaults to <c>true</c> for backwards-compatible migration;
    /// set to <c>false</c> in Production once legacy submissions have been backfilled so unowned records
    /// fail closed with HTTP 403.
    /// </summary>
    public bool AllowLegacyUnownedSubmissions { get; init; } = true;
}
