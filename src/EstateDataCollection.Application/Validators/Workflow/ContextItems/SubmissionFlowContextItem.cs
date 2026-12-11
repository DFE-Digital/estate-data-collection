namespace EstateDataCollection.Application.Validators.Workflow.ContextItems;

public sealed record SubmissionFlowContextItem(
    Guid? SubmissionId,
    bool IsDraftUpdate,
    int? DraftCount = null) : IWorkflowContextItem;
