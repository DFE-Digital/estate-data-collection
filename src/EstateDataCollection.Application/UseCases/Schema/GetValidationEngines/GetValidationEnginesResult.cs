using EstateDataCollection.Application.Models;

namespace EstateDataCollection.Application.UseCases.Schema.GetValidationEngines;

public sealed record GetValidationEnginesResult(
    IReadOnlyList<WorkflowEngineDescriptor> Engines);
