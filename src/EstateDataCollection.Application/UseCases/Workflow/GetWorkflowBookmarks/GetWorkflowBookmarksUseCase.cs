using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Workflow.Bookmarks;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;

/// <summary>
/// Read-only Admin Operator use case inspecting durable <see cref="WorkflowSuspensionBookmark"/> records
/// stored under Core <c>workflow-bookmarks/**</c> for async workflow monitoring, overdue detection,
/// and Application Insights W3C trace correlation (ADR 0031).
/// </summary>
public sealed class GetWorkflowBookmarksUseCase(
    IWorkflowBookmarkStore bookmarkStore,
    IPipelineDispatcher? pipelineDispatcher = null,
    TimeProvider? timeProvider = null
) : IUseCase<GetWorkflowBookmarksResult, GetWorkflowBookmarksRequest>
{
    public async Task<Result<GetWorkflowBookmarksResult>> ExecuteAsync(
        GetWorkflowBookmarksRequest request,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = timeProvider?.GetUtcNow() ?? DateTimeOffset.UtcNow;
        var pipelineFilter = string.IsNullOrWhiteSpace(request.PipelineName)
            ? null
            : request.PipelineName.Trim();
        var query = string.IsNullOrWhiteSpace(request.Query)
            ? null
            : request.Query.Trim();

        // Load all statuses for the selected pipeline (or all pipelines) so summaries reflect accurate counts.
        var listResult = await bookmarkStore.ListAsync(
            pipelineName: pipelineFilter,
            status: null,
            cancellationToken: cancellationToken);

        if (listResult.IsFailure)
        {
            return listResult.Error;
        }

        var stepsById = WorkflowBookmarkProjection.BuildStepLookup(pipelineDispatcher);
        var diagnostics = listResult.Value
            .Select(b => WorkflowBookmarkProjection.ToDiagnosticItem(b, nowUtc, stepsById))
            .ToArray();

        var totalCount = diagnostics.Length;
        var suspendedCount = diagnostics.Count(d => d.Bookmark.Status == WorkflowBookmarkStatus.Suspended);
        var overdueCount = diagnostics.Count(d => d.IsOverdue);
        var timedOutCount = diagnostics.Count(d => d.Bookmark.Status == WorkflowBookmarkStatus.TimedOut);
        var failedCount = diagnostics.Count(d => d.Bookmark.Status == WorkflowBookmarkStatus.Failed);
        var cancelledCount = diagnostics.Count(d => d.Bookmark.Status == WorkflowBookmarkStatus.Cancelled);
        var resumedCount = diagnostics.Count(d => d.Bookmark.Status == WorkflowBookmarkStatus.Resumed);

        var registeredPipelineNames = pipelineDispatcher?.GetRegisteredDefinitions()
            .Select(d => d.Name)
            .ToArray()
            ?? [];

        var availablePipelines = registeredPipelineNames
            .Concat(diagnostics.Select(d => d.Bookmark.PipelineName))
            .Concat(pipelineFilter is not null ? [pipelineFilter] : [])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var summaryPipelineNames = pipelineFilter is not null
            ? [pipelineFilter]
            : availablePipelines;
        var pipelineSummaries = WorkflowBookmarkProjection.BuildPipelineSummaries(diagnostics, summaryPipelineNames);

        var filtered = diagnostics
            .Where(d => !request.Status.HasValue || d.Bookmark.Status == request.Status.Value)
            .Where(d => !request.OverdueOnly || d.IsOverdue)
            .Where(d => MatchesQuery(d, query))
            .OrderByDescending(d => d.IsOverdue)
            .ThenByDescending(d => d.Bookmark.SuspendedAtUtc)
            .ThenBy(d => d.Bookmark.CorrelationKey, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var isStorageBacked = bookmarkStore is not NullWorkflowBookmarkStore;

        return new GetWorkflowBookmarksResult(
            Bookmarks: filtered,
            TotalCount: totalCount,
            SuspendedCount: suspendedCount,
            OverdueCount: overdueCount,
            TimedOutCount: timedOutCount,
            FailedCount: failedCount,
            CancelledCount: cancelledCount,
            ResumedCount: resumedCount,
            AvailablePipelineNames: availablePipelines,
            FilteredPipelineName: pipelineFilter,
            FilteredStatus: request.Status?.ToNode(),
            OverdueOnly: request.OverdueOnly,
            Query: query,
            IsStorageBacked: isStorageBacked,
            EvaluatedAtUtc: nowUtc,
            PipelineSummaries: pipelineSummaries);
    }

    private static bool MatchesQuery(WorkflowBookmarkDiagnosticItem item, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        var b = item.Bookmark;
        return b.CorrelationKey.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               b.PipelineName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               b.SuspendedAtStepId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               (item.SuspendedAtStepDisplayName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               b.WaitingForEvent.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               b.OriginExecutionId.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
               (b.ResumedExecutionId?.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (b.OriginTraceId?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (b.ResumedTraceId?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (b.ResumedPipelineName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (b.FailureSummary?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (b.Reason?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (item.SubmissionId?.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (item.FileId?.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (item.OrgKey?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (item.FileName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
    }
}
