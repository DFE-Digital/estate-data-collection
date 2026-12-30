namespace EstateDataCollection.Application.UseCases.Workflow.GetWorkflowBookmarkDetail;

public sealed record GetWorkflowBookmarkDetailRequest(
    string PipelineName,
    string CorrelationKey);
