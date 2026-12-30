using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;
using EstateDataCollection.Common.Routing;

namespace EstateDataCollection.Admin.UI.Models.ViewModels;

public sealed record WorkflowPipelineSummaryRowViewModel(
    string PipelineName,
    string FilterUrl,
    bool IsSelected,
    int WaitingCount,
    int OverdueCount,
    int FailedCount,
    int ResumedCount)
{
    public bool HasOverdue => OverdueCount > 0;
    public bool HasFailed => FailedCount > 0;
    public string OverdueBadgeText => $"{OverdueCount} overdue";
    public string FailedBadgeText => $"{FailedCount} failed";

    public static WorkflowPipelineSummaryRowViewModel From(
        WorkflowPipelineBookmarkSummary summary,
        string? activePipelineFilter) =>
        new(
            PipelineName: summary.PipelineName,
            FilterUrl: AppRoutes.AdminUi.WorkflowBookmarksFiltered(pipelineName: summary.PipelineName),
            IsSelected: !string.IsNullOrWhiteSpace(activePipelineFilter) &&
                        string.Equals(summary.PipelineName, activePipelineFilter, StringComparison.OrdinalIgnoreCase),
            WaitingCount: summary.WaitingCount,
            OverdueCount: summary.OverdueCount,
            FailedCount: summary.FailedCount,
            ResumedCount: summary.ResumedCount);
}
