namespace EstateDataCollection.Application.Validators.Workflow.ContextItems;

public sealed record IdentifierContextItem(
    PayloadIdentifierExtractor.ExtractionEvaluation Evaluation) : IWorkflowContextItem;
