using EstateDataCollection.Common;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.UseCases.Organisations.GetSecurityAlerts;

/// <summary>
/// Per-organisation security rollup combining O(1) <see cref="OrganisationSecurityFlagSummary"/> metrics
/// with canonical <see cref="OrganisationEnvelope"/> metadata (<see cref="DisplayName"/>, <see cref="OrganisationStatus"/>).
/// </summary>
public sealed record OrganisationSecurityAlertSummary(
    string OrgKey,
    string? DisplayName,
    Node<OrganisationStatus>? OrganisationStatus,
    Node<ActorType>? ActorType,
    int TotalIncidents,
    DateTimeOffset? FirstIncidentAtUtc,
    DateTimeOffset? LastIncidentAtUtc,
    Guid? LastEventId,
    Guid? LastSubmissionId,
    Guid? LastFileId,
    IReadOnlyList<string> RecentMalwareNames);

public sealed record GetSecurityAlertsResult(
    IReadOnlyList<OrganisationSecurityAlertSummary> Summaries,
    int TotalOrganisationsFlagged,
    int TotalIncidents,
    int OrganisationsActiveLast24Hours,
    int SuspendedOrRevokedOrganisations,
    string? SelectedOrgKey,
    OrganisationSecurityAlertSummary? SelectedOrganisation,
    IReadOnlyList<OrganisationSecurityFlag> SelectedOrganisationFlags,
    IReadOnlyList<string> AvailableOrgKeys,
    string? Query,
    bool IsStorageBacked,
    DateTimeOffset EvaluatedAtUtc);
