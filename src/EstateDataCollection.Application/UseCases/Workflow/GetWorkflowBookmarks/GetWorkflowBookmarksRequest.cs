using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarks;

public sealed record GetWorkflowBookmarksRequest(
    string? PipelineName = null,
    WorkflowBookmarkStatus? Status = null,
    bool OverdueOnly = false,
    string? Query = null);
