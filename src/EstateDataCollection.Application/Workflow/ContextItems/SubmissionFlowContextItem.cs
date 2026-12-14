using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;

namespace EstateDataCollection.Application.Workflow.ContextItems;

public sealed record SubmissionFlowContextItem(
    Guid? SubmissionId,
    bool IsDraftUpdate,
    int? DraftCount = null) : IWorkflowContextItem;
