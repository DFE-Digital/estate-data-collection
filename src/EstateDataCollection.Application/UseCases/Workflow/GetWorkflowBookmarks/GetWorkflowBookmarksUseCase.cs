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

        // Load all statuses for the selected pipeline (or all pipelines) so KPI cards reflect accurate status counts.
        var listResult = await bookmarkStore.ListAsync(
            pipelineName: pipelineFilter,
            status: null,
            cancellationToken: cancellationToken);

        if (listResult.IsFailure)
        {
            return listResult.Error;
        }

        var diagnostics = listResult.Value
            .Select(b => ToDiagnosticItem(b, nowUtc))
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
            ?? [];

        var availablePipelines = registeredPipelineNames
            .Concat(diagnostics.Select(d => d.Bookmark.PipelineName))
            .Concat(pipelineFilter is not null ? [pipelineFilter] : [])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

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
            EvaluatedAtUtc: nowUtc);
    }

    private static WorkflowBookmarkDiagnosticItem ToDiagnosticItem(
        WorkflowSuspensionBookmark bookmark,
        DateTimeOffset nowUtc)
    {
        var isOverdue = bookmark.IsExpiredAt(nowUtc);
        var endTime = bookmark.CompletedAtUtc ?? nowUtc;
        var elapsed = endTime > bookmark.SuspendedAtUtc
            ? endTime - bookmark.SuspendedAtUtc
            : TimeSpan.Zero;

        var submissionId = TryExtractGuid(bookmark.EntityRef, "submissionId")
                           ?? TryExtractGuid(bookmark.ScopeContext, "submission.id");

        var fileId = TryExtractGuid(bookmark.EntityRef, "fileId")
                     ?? TryExtractGuid(bookmark.ScopeContext, "file.id")
                     ?? (string.Equals(bookmark.EntityType, "SubmissionFile", StringComparison.OrdinalIgnoreCase) &&
                         Guid.TryParse(bookmark.CorrelationKey, out var parsedCorrelation)
                         ? parsedCorrelation
                         : null);

        var orgKey = TryExtractString(bookmark.EntityRef, "orgKey")
                     ?? TryExtractString(bookmark.ScopeContext, "actor.org_key");

        var fileName = TryExtractString(bookmark.EntityRef, "fileName");

        return new WorkflowBookmarkDiagnosticItem(
            Bookmark: bookmark,
            Status: bookmark.Status.ToNode(),
            IsOverdue: isOverdue,
            ElapsedDuration: elapsed,
            SubmissionId: submissionId,
            FileId: fileId,
            OrgKey: orgKey,
            FileName: fileName);
    }

    private static Guid? TryExtractGuid(IReadOnlyDictionary<string, string>? map, string key)
    {
        if (map is null)
        {
            return null;
        }

        foreach (var kvp in map)
        {
            if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParse(kvp.Value, out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static string? TryExtractString(IReadOnlyDictionary<string, string>? map, string key)
    {
        if (map is null)
        {
            return null;
        }

        foreach (var kvp in map)
        {
            if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(kvp.Value))
            {
                return kvp.Value.Trim();
            }
        }

        return null;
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
