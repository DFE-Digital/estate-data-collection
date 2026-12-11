namespace EstateDataCollection.Application.Validators.Workflow.ContextItems;

public sealed record PayloadContextItem(string RawPayloadJson) : IWorkflowContextItem;
