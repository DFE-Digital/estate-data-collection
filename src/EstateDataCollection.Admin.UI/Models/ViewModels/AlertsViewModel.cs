using System.Globalization;
using EstateDataCollection.Application.UseCases.Organisations.GetSecurityAlerts;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record AlertsViewModel(
    AdminPageMeta Page,
    GetSecurityAlertsResult? Result,
    Error? PageError = null)
{
    public ErrorSummaryViewModel? ErrorSummary => ErrorSummaryViewModel.From(PageError);

    public bool HasResult => Result is not null;

    public bool ShowStorageDisabledNotice => Result is { IsStorageBacked: false };

    public string SelectedOrgKey => Result?.SelectedOrgKey ?? string.Empty;

    public bool HasSelectedOrg => !string.IsNullOrWhiteSpace(SelectedOrgKey);

    public string SearchQuery => Result?.Query ?? string.Empty;

    public bool HasActiveFilters =>
        HasSelectedOrg || !string.IsNullOrWhiteSpace(SearchQuery);

    public string ClearFiltersUrl => AppRoutes.AdminUi.Alerts;

    public int TotalOrganisationsFlagged => Result?.TotalOrganisationsFlagged ?? 0;

    public int TotalIncidents => Result?.TotalIncidents ?? 0;

    public int OrganisationsActiveLast24Hours => Result?.OrganisationsActiveLast24Hours ?? 0;

    public int SuspendedOrRevokedOrganisations => Result?.SuspendedOrRevokedOrganisations ?? 0;

    public string EvaluatedAtDisplay =>
        Result is not null
            ? Result.EvaluatedAtUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
            : "—";

    public IReadOnlyList<SelectSchemaFilterOptionViewModel> OrganisationOptions =>
        _organisationOptions ??= (Result?.AvailableOrgKeys ?? [])
            .Select(key => new SelectSchemaFilterOptionViewModel(
                Value: key,
                Label: key,
                IsSelected: string.Equals(key, SelectedOrgKey, StringComparison.OrdinalIgnoreCase)))
            .ToList();

    private IReadOnlyList<SelectSchemaFilterOptionViewModel>? _organisationOptions;

    public IReadOnlyList<OrganisationSecurityAlertRowViewModel> SummaryRows =>
        _summaryRows ??= (Result?.Summaries ?? [])
            .Select(s => OrganisationSecurityAlertRowViewModel.From(s, Result?.SelectedOrgKey))
            .ToList();

    private IReadOnlyList<OrganisationSecurityAlertRowViewModel>? _summaryRows;

    public bool HasSummaryRows => SummaryRows.Count > 0;

    public int FilteredSummaryCount => SummaryRows.Count;

    public OrganisationSecurityAlertRowViewModel? SelectedOrganisation =>
        _selectedOrganisation ??= Result?.SelectedOrganisation is { } selected
            ? OrganisationSecurityAlertRowViewModel.From(selected, Result.SelectedOrgKey)
            : null;

    private OrganisationSecurityAlertRowViewModel? _selectedOrganisation;

    public bool HasSelectedOrganisationDetail => SelectedOrganisation is not null;

    public IReadOnlyList<SecurityFlagIncidentRowViewModel> IncidentRows =>
        _incidentRows ??= (Result?.SelectedOrganisationFlags ?? [])
            .Select(SecurityFlagIncidentRowViewModel.From)
            .ToList();

    private IReadOnlyList<SecurityFlagIncidentRowViewModel>? _incidentRows;

    public bool HasIncidentRows => IncidentRows.Count > 0;

    public int IncidentCount => IncidentRows.Count;
}
