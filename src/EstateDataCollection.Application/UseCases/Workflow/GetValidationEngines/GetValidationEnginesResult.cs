using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Models.Validation;

namespace EstateDataCollection.Application.UseCases.Workflow.GetValidationEngines;

public sealed record GetValidationEnginesResult(
    IReadOnlyList<WorkflowEngineDescriptor> Engines,
    IReadOnlyList<ContractDialectDescriptor>? Dialects = null);
