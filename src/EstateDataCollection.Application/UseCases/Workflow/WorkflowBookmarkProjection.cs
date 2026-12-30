using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Common;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.UseCases.Workflow;

/// <summary>
/// Shared projection helpers for turning persisted <see cref="WorkflowSuspensionBookmark"/> records
/// and registered pipeline metadata into operational diagnostics (ADR 0031).
/// </summary>
internal static class WorkflowBookmarkProjection
{
    public static Dictionary<string, IWorkflowStep> BuildStepLookup(IPipelineDispatcher? pipelineDispatcher)
    {
        var stepsById = new Dictionary<string, IWorkflowStep>(StringComparer.OrdinalIgnoreCase);
        if (pipelineDispatcher is null)
        {
            return stepsById;
        }

        foreach (var step in pipelineDispatcher.GetRegisteredSteps())
        {
            if (step is not null && !string.IsNullOrWhiteSpace(step.StepId))
            {
                stepsById[step.StepId] = step;
            }
        }

        return stepsById;
    }

    public static WorkflowBookmarkDiagnosticItem ToDiagnosticItem(
        WorkflowSuspensionBookmark bookmark,
        DateTimeOffset nowUtc,
        IReadOnlyDictionary<string, IWorkflowStep>? stepsById = null)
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

        string? stepDisplayName = null;
        if (stepsById is not null &&
            !string.IsNullOrWhiteSpace(bookmark.SuspendedAtStepId) &&
            stepsById.TryGetValue(bookmark.SuspendedAtStepId, out var step))
        {
            stepDisplayName = step.EngineDescriptor.DisplayName;
        }

        return new WorkflowBookmarkDiagnosticItem(
            Bookmark: bookmark,
            Status: bookmark.Status.ToNode(),
            IsOverdue: isOverdue,
            ElapsedDuration: elapsed,
            SubmissionId: submissionId,
            FileId: fileId,
            OrgKey: orgKey,
            FileName: fileName,
            SuspendedAtStepDisplayName: stepDisplayName);
    }

    public static IReadOnlyList<WorkflowPipelineBookmarkSummary> BuildPipelineSummaries(
        IReadOnlyList<WorkflowBookmarkDiagnosticItem> diagnostics,
        IEnumerable<string> pipelineNames)
    {
        var grouped = diagnostics
            .GroupBy(d => d.Bookmark.PipelineName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

        var allNames = pipelineNames
            .Concat(grouped.Keys)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        return allNames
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
            .ToArray();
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
}
