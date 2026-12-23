using System.Globalization;
using EstateDataCollection.Application.UseCases.Organisations.GetSecurityAlerts;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

/// <summary>
/// Read-only Admin Operator view model for a per-organisation security flag rollup row (ADR 0018, ADR 0023, ADR 0034).
/// </summary>
public sealed record OrganisationSecurityAlertRowViewModel(
    string OrgKey,
    string DisplayName,
    bool HasDistinctDisplayName,
    bool HasOrganisationStatus,
    string OrganisationStatusText,
    string OrganisationStatusTagCssClass,
    bool HasActorType,
    string ActorTypeDisplay,
    int TotalIncidents,
    string FirstIncidentDisplay,
    string LastIncidentDisplay,
    bool HasLastSubmission,
    string LastSubmissionShortId,
    string LastSubmissionFilesUrl,
    IReadOnlyList<string> RecentMalwareNames,
    string InspectUrl,
    string SubmissionsUrl,
    bool IsSelected)
{
    public bool HasRecentMalwareNames => RecentMalwareNames.Count > 0;

    public static OrganisationSecurityAlertRowViewModel From(
        OrganisationSecurityAlertSummary summary,
        string? selectedOrgKey = null)
    {
        var displayName = string.IsNullOrWhiteSpace(summary.DisplayName)
            ? summary.OrgKey
            : summary.DisplayName.Trim();

        var hasDistinctDisplayName = !string.Equals(displayName, summary.OrgKey, StringComparison.OrdinalIgnoreCase);

        var hasOrgStatus = summary.OrganisationStatus is not null;
        var (statusText, statusCss) = summary.OrganisationStatus?.Key switch
        {
            OrganisationStatus.Active => ("Active", "govuk-tag govuk-tag--green"),
            OrganisationStatus.Suspended => ("Suspended", "govuk-tag govuk-tag--orange"),
            OrganisationStatus.Revoked => ("Revoked", "govuk-tag govuk-tag--red"),
            _ => ("No envelope", "govuk-tag govuk-tag--grey")
        };

        var hasActorType = summary.ActorType is not null && summary.ActorType.Key != ActorType.Unknown;
        var actorTypeDisplay = hasActorType ? summary.ActorType!.Name : string.Empty;

        var hasLastSubmission = summary.LastSubmissionId.HasValue && summary.LastSubmissionId.Value != Guid.Empty;
        var lastSubmissionShortId = string.Empty;
        var lastSubmissionFilesUrl = AppRoutes.AdminUi.Submissions;
        if (hasLastSubmission)
        {
            var idStr = summary.LastSubmissionId!.Value.ToString();
            lastSubmissionShortId = idStr.Length >= 13 ? $"{idStr[..8]}…{idStr[^4..]}" : idStr;
            lastSubmissionFilesUrl = AppRoutes.AdminUi.SubmissionDetailFiles(summary.LastSubmissionId.Value);
        }

        var isSelected = !string.IsNullOrWhiteSpace(selectedOrgKey) &&
                         string.Equals(summary.OrgKey, selectedOrgKey, StringComparison.OrdinalIgnoreCase);

        return new OrganisationSecurityAlertRowViewModel(
            OrgKey: summary.OrgKey,
            DisplayName: displayName,
            HasDistinctDisplayName: hasDistinctDisplayName,
            HasOrganisationStatus: hasOrgStatus,
            OrganisationStatusText: statusText,
            OrganisationStatusTagCssClass: statusCss,
            HasActorType: hasActorType,
            ActorTypeDisplay: actorTypeDisplay,
            TotalIncidents: summary.TotalIncidents,
            FirstIncidentDisplay: summary.FirstIncidentAtUtc.HasValue
                ? summary.FirstIncidentAtUtc.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)
                : "—",
            LastIncidentDisplay: summary.LastIncidentAtUtc.HasValue
                ? summary.LastIncidentAtUtc.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)
                : "—",
            HasLastSubmission: hasLastSubmission,
            LastSubmissionShortId: lastSubmissionShortId,
            LastSubmissionFilesUrl: lastSubmissionFilesUrl,
            RecentMalwareNames: summary.RecentMalwareNames,
            InspectUrl: AppRoutes.AdminUi.AlertOrganisationDetail(summary.OrgKey),
            SubmissionsUrl: AppRoutes.AdminUi.SubmissionsFiltered(orgKey: summary.OrgKey),
            IsSelected: isSelected);
    }
}
