using System.Globalization;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record SubmissionsViewModel(
    AdminPageMeta Page,
    GetSubmissionsResult? Result,
    Error? PageError = null)
{
    public ErrorSummaryViewModel? ErrorSummary => ErrorSummaryViewModel.From(PageError);

    public string SelectedSchemaName => Result?.SchemaName ?? string.Empty;

    public string SelectedVersionDisplay => Result?.SchemaVersion?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    public bool HasSelectedVersion => !string.IsNullOrWhiteSpace(SelectedVersionDisplay);

    public SubmissionStatusFilter SelectedStatus => Result?.Status?.Key ?? SubmissionStatusFilter.All;

    public string SearchQuery => Result?.Query ?? string.Empty;

    public string SelectedOwnerOrgKey => Result?.OwnerOrgKey ?? string.Empty;

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(SelectedSchemaName) ||
        Result?.SchemaVersion is not null ||
        SelectedStatus != SubmissionStatusFilter.All ||
        !string.IsNullOrWhiteSpace(SearchQuery) ||
        !string.IsNullOrWhiteSpace(SelectedOwnerOrgKey);

    public IReadOnlyList<SelectSchemaFilterOptionViewModel> OrgOptions
    {
        get
        {
            return _orgOptions ??= (Result?.AvailableOrgKeys ?? [])
                .Select(org => new SelectSchemaFilterOptionViewModel(
                    Value: org,
                    Label: org,
                    IsSelected: string.Equals(org, SelectedOwnerOrgKey, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
    }

    private IReadOnlyList<SelectSchemaFilterOptionViewModel>? _orgOptions;

    public IReadOnlyList<SelectSchemaFilterOptionViewModel> SchemaOptions
    {
        get
        {
            return _schemaOptions ??= (Result?.AvailableSchemaNames ?? [])
                .Select(name => new SelectSchemaFilterOptionViewModel(
                    Value: name,
                    Label: name,
                    IsSelected: string.Equals(name, SelectedSchemaName, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
    }

    private IReadOnlyList<SelectSchemaFilterOptionViewModel>? _schemaOptions;

    public IReadOnlyList<SubmissionStatusFilterOptionViewModel> StatusOptions
    {
        get
        {
            return _statusOptions ??=
            [
                new(nameof(SubmissionStatusFilter.All), AdminUiMessages.FilterStatusAllStates,
                    SelectedStatus == SubmissionStatusFilter.All),
                new(nameof(SubmissionStatusFilter.Draft), AdminUiMessages.FilterStatusDraftAllInProgress,
                    SelectedStatus == SubmissionStatusFilter.Draft),
                new(nameof(SubmissionStatusFilter.DraftWithPayload), AdminUiMessages.SubmissionDraftPayloadSavedText,
                    SelectedStatus == SubmissionStatusFilter.DraftWithPayload),
                new(nameof(SubmissionStatusFilter.AwaitingPayload), AdminUiMessages.SubmissionDraftAwaitingPayloadText,
                    SelectedStatus == SubmissionStatusFilter.AwaitingPayload),
                new(nameof(SubmissionStatusFilter.Finalised), AdminUiMessages.FilterStatusFinalisedReadyForCde,
                    SelectedStatus == SubmissionStatusFilter.Finalised)
            ];
        }
    }

    private IReadOnlyList<SubmissionStatusFilterOptionViewModel>? _statusOptions;

    public IReadOnlyList<SubmissionListItemViewModel> Items
    {
        get
        {
            return _items ??= (Result?.Submissions ?? [])
                .Select(SubmissionListItemViewModel.From)
                .ToList();
        }
    }

    private IReadOnlyList<SubmissionListItemViewModel>? _items;

    public bool HasItems => Items.Count > 0;

    public int TotalCount => Items.Count;

    public int DraftCount
    {
        get { return Result?.Submissions.Count(s => !s.IsFinalised) ?? 0; }
    }

    public int FinalisedCount
    {
        get { return Result?.Submissions.Count(s => s.IsFinalised) ?? 0; }
    }
}
