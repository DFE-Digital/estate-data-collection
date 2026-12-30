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

    public string FilterSummaryLabel =>
        HasActiveFilters ? "Filter bookmarks (filters applied)" : "Filter bookmarks";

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
            ? Result.EvaluatedAtUtc.ToUniversalTime().ToString("d MMM yyyy, HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
            : "—";

    public string StatusSummaryLead => BuildStatusSummary().Lead;

    public string StatusSummaryBody => BuildStatusSummary().Body;

    public bool HasStatusSummaryBody => !string.IsNullOrWhiteSpace(StatusSummaryBody);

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

    public IReadOnlyList<WorkflowPipelineSummaryRowViewModel> PipelineRows =>
        _pipelineRows ??= BuildPipelineRows();

    private IReadOnlyList<WorkflowPipelineSummaryRowViewModel>? _pipelineRows;

    public bool HasPipelineRows => PipelineRows.Count > 0;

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
            new(nameof(WorkflowBookmarkStatus.Suspended), "Waiting (awaiting external event)",
                string.Equals(SelectedStatusValue, nameof(WorkflowBookmarkStatus.Suspended), StringComparison.OrdinalIgnoreCase)),
            new(nameof(WorkflowBookmarkStatus.Resumed), "Resumed (completed)",
                string.Equals(SelectedStatusValue, nameof(WorkflowBookmarkStatus.Resumed), StringComparison.OrdinalIgnoreCase)),
            new(nameof(WorkflowBookmarkStatus.TimedOut), "Timed out (expired)",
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

    private IReadOnlyList<WorkflowPipelineSummaryRowViewModel> BuildPipelineRows()
    {
        if (Result is null)
        {
            return [];
        }

        if (Result.PipelineSummaries is { Count: > 0 } summaries)
        {
            return summaries
                .Select(s => WorkflowPipelineSummaryRowViewModel.From(s, Result.FilteredPipelineName))
                .ToList();
        }

        // Backwards-compatible fallback when a caller constructs GetWorkflowBookmarksResult without PipelineSummaries.
        var grouped = Result.Bookmarks
            .GroupBy(b => b.Bookmark.PipelineName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

        var names = (Result.AvailablePipelineNames ?? [])
            .Concat(grouped.Keys)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        return names
            .Select(name =>
            {
                grouped.TryGetValue(name, out var items);
                items ??= [];
                return new WorkflowPipelineBookmarkSummary(
                    PipelineName: name,
                    WaitingCount: items.Count(d => d.Bookmark.Status == WorkflowBookmarkStatus.Suspended),
                    OverdueCount: items.Count(d => d.IsOverdue),
                    FailedCount: items.Count(d => d.Bookmark.Status == WorkflowBookmarkStatus.Failed),
                    TimedOutCount: items.Count(d => d.Bookmark.Status == WorkflowBookmarkStatus.TimedOut),
                    ResumedCount: items.Count(d => d.Bookmark.Status == WorkflowBookmarkStatus.Resumed),
                    CancelledCount: items.Count(d => d.Bookmark.Status == WorkflowBookmarkStatus.Cancelled),
                    TotalCount: items.Length);
            })
            .OrderByDescending(p => p.OverdueCount)
            .ThenByDescending(p => p.WaitingCount)
            .ThenByDescending(p => p.FailedCount + p.TimedOutCount)
            .ThenBy(p => p.PipelineName, StringComparer.OrdinalIgnoreCase)
            .Select(s => WorkflowPipelineSummaryRowViewModel.From(s, Result.FilteredPipelineName))
            .ToList();
    }

    private (string Lead, string Body) BuildStatusSummary()
    {
        if (Result is null)
        {
            return (string.Empty, string.Empty);
        }

        if (OverdueCount > 0)
        {
            var lead = OverdueCount == 1
                ? "1 bookmark is overdue."
                : $"{OverdueCount} bookmarks are overdue.";

            var overdueEvents = Result.Bookmarks
                .Where(b => b.IsOverdue)
                .Select(b => b.Bookmark.WaitingForEvent)
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            string body;
            if (overdueEvents.Length == 1)
            {
                var subject = OverdueCount switch
                {
                    1 => "It is",
                    2 => "Both are",
                    _ => "All are"
                };
                body = $"{subject} waiting for {DescribeWaitingEvent(overdueEvents[0])}.";
            }
            else if (SuspendedCount > OverdueCount)
            {
                body = $"{SuspendedCount} bookmarks are waiting in total.";
            }
            else
            {
                body = "Inspect each bookmark to check expiry and diagnostics.";
            }

            if (FailedCount > 0)
            {
                body = $"{body} {FailedCount} failed.";
            }

            return (lead, body);
        }

        if (SuspendedCount > 0)
        {
            var lead = SuspendedCount == 1
                ? "1 bookmark is waiting."
                : $"{SuspendedCount} bookmarks are waiting.";
            var body = FailedCount > 0
                ? $"None are overdue. {FailedCount} failed."
                : "None are overdue.";
            return (lead, body);
        }

        if (FailedCount > 0 || TimedOutCount > 0)
        {
            var attention = FailedCount + TimedOutCount;
            var lead = attention == 1
                ? "1 bookmark needs attention."
                : $"{attention} bookmarks need attention.";
            var parts = new List<string>(2);
            if (FailedCount > 0)
            {
                parts.Add($"{FailedCount} failed");
            }

            if (TimedOutCount > 0)
            {
                parts.Add($"{TimedOutCount} timed out");
            }

            return (lead, $"{string.Join(", ", parts)}.");
        }

        if (TotalCount > 0)
        {
            var noun = TotalCount == 1 ? "bookmark" : "bookmarks";
            return ("No bookmarks are waiting or overdue.", $"{TotalCount} retained {noun} recorded.");
        }

        return ("No workflow bookmarks recorded.", "Suspended and retained asynchronous workflow runs will appear here.");
    }

    private static string DescribeWaitingEvent(string waitingForEvent) =>
        string.Equals(waitingForEvent, "FileScanVerdictReceived", StringComparison.OrdinalIgnoreCase)
            ? "a file scan result"
            : waitingForEvent;
}
