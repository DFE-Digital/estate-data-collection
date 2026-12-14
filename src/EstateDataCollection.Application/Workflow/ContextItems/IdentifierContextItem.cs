using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;

namespace EstateDataCollection.Application.Workflow.ContextItems;

public sealed record IdentifierContextItem(
    PayloadIdentifierExtractor.ExtractionEvaluation Evaluation) : IWorkflowContextItem;
