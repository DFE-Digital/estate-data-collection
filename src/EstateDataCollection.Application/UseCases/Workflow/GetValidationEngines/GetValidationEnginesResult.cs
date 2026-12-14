using EstateDataCollection.Application.Models.Validation;

namespace EstateDataCollection.Application.UseCases.Workflow.GetValidationEngines;

public sealed record GetValidationEnginesResult(
    IReadOnlyList<WorkflowEngineDescriptor> Engines);
