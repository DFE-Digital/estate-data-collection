using System.Globalization;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record WorkflowBookmarksViewModel(
    AdminPageMeta Page,
    GetWorkflowBookmarksResult? Result,
    Error? PageError = null)
{
    public ErrorSummaryViewModel? ErrorSummary => ErrorSummaryViewModel.From(PageError);

    public bool HasResult => Result is not null;

    public bool ShowStorageDisabledNotice => Result is { IsStorageBacked: false };

    public string FilteredPipelineName => Result?.FilteredPipelineName ?? string.Empty;

    public string SelectedStatusValue => Result?.FilteredStatus?.Key.ToString() ?? string.Empty;

    public bool OverdueOnly => Result?.OverdueOnly ?? false;

    public string SearchQuery => Result?.Query ?? string.Empty;

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(FilteredPipelineName) ||
        Result?.FilteredStatus is not null ||
        OverdueOnly ||
        !string.IsNullOrWhiteSpace(SearchQuery);

    public int TotalCount => Result?.TotalCount ?? 0;

    public int SuspendedCount => Result?.SuspendedCount ?? 0;

    public int OverdueCount => Result?.OverdueCount ?? 0;

    public int TimedOutCount => Result?.TimedOutCount ?? 0;

    public int FailedCount => Result?.FailedCount ?? 0;

    public int CancelledCount => Result?.CancelledCount ?? 0;

    public int ResumedCount => Result?.ResumedCount ?? 0;

    public int FilteredCount => Items.Count;

    public string EvaluatedAtDisplay =>
        Result is not null
            ? Result.EvaluatedAtUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
            : "—";

    public string SuspendedFilterUrl =>
        AppRoutes.AdminUi.WorkflowBookmarksFiltered(
            pipelineName: Result?.FilteredPipelineName,
            status: nameof(WorkflowBookmarkStatus.Suspended));

    public string OverdueFilterUrl =>
        AppRoutes.AdminUi.WorkflowBookmarksFiltered(
            pipelineName: Result?.FilteredPipelineName,
            overdueOnly: true);

    public string FailedFilterUrl =>
        AppRoutes.AdminUi.WorkflowBookmarksFiltered(
            pipelineName: Result?.FilteredPipelineName,
            status: nameof(WorkflowBookmarkStatus.Failed));

    public string TimedOutFilterUrl =>
        AppRoutes.AdminUi.WorkflowBookmarksFiltered(
            pipelineName: Result?.FilteredPipelineName,
            status: nameof(WorkflowBookmarkStatus.TimedOut));

    public IReadOnlyList<SelectSchemaFilterOptionViewModel> PipelineOptions =>
        _pipelineOptions ??= (Result?.AvailablePipelineNames ?? [])
            .Select(name => new SelectSchemaFilterOptionViewModel(
                Value: name,
                Label: name,
                IsSelected: string.Equals(name, FilteredPipelineName, StringComparison.OrdinalIgnoreCase)))
            .ToList();

    private IReadOnlyList<SelectSchemaFilterOptionViewModel>? _pipelineOptions;

    public IReadOnlyList<SelectSchemaFilterOptionViewModel> StatusOptions =>
        _statusOptions ??=
        [
            new(string.Empty, "All bookmark states", string.IsNullOrEmpty(SelectedStatusValue)),
            new(nameof(WorkflowBookmarkStatus.Suspended), "Suspended (awaiting external event)",
                string.Equals(SelectedStatusValue, nameof(WorkflowBookmarkStatus.Suspended), StringComparison.OrdinalIgnoreCase)),
            new(nameof(WorkflowBookmarkStatus.Resumed), "Resumed (completed)",
                string.Equals(SelectedStatusValue, nameof(WorkflowBookmarkStatus.Resumed), StringComparison.OrdinalIgnoreCase)),
            new(nameof(WorkflowBookmarkStatus.TimedOut), "TimedOut (expired)",
                string.Equals(SelectedStatusValue, nameof(WorkflowBookmarkStatus.TimedOut), StringComparison.OrdinalIgnoreCase)),
            new(nameof(WorkflowBookmarkStatus.Failed), "Failed",
                string.Equals(SelectedStatusValue, nameof(WorkflowBookmarkStatus.Failed), StringComparison.OrdinalIgnoreCase)),
            new(nameof(WorkflowBookmarkStatus.Cancelled), "Cancelled",
                string.Equals(SelectedStatusValue, nameof(WorkflowBookmarkStatus.Cancelled), StringComparison.OrdinalIgnoreCase))
        ];

    private IReadOnlyList<SelectSchemaFilterOptionViewModel>? _statusOptions;

    public IReadOnlyList<WorkflowBookmarkRowViewModel> Items =>
        _items ??= (Result?.Bookmarks ?? [])
            .Select(WorkflowBookmarkRowViewModel.From)
            .ToList();

    private IReadOnlyList<WorkflowBookmarkRowViewModel>? _items;

    public bool HasItems => Items.Count > 0;
}
