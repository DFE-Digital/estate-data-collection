using EstateDataCollection.Common;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;

public sealed record WorkflowBookmarkDiagnosticItem(
    WorkflowSuspensionBookmark Bookmark,
    Node<WorkflowBookmarkStatus> Status,
    bool IsOverdue,
    TimeSpan ElapsedDuration,
    Guid? SubmissionId,
    Guid? FileId,
    string? OrgKey,
    string? FileName,
    string? SuspendedAtStepDisplayName = null);

public sealed record WorkflowPipelineBookmarkSummary(
    string PipelineName,
    int WaitingCount,
    int OverdueCount,
    int FailedCount,
    int TimedOutCount,
    int ResumedCount,
    int CancelledCount,
    int TotalCount);

public sealed record GetWorkflowBookmarksResult(
    IReadOnlyList<WorkflowBookmarkDiagnosticItem> Bookmarks,
    int TotalCount,
    int SuspendedCount,
    int OverdueCount,
    int TimedOutCount,
    int FailedCount,
    int CancelledCount,
    int ResumedCount,
    IReadOnlyList<string> AvailablePipelineNames,
    string? FilteredPipelineName,
    Node<WorkflowBookmarkStatus>? FilteredStatus,
    bool OverdueOnly,
    string? Query,
    bool IsStorageBacked,
    DateTimeOffset EvaluatedAtUtc,
    IReadOnlyList<WorkflowPipelineBookmarkSummary>? PipelineSummaries = null);
