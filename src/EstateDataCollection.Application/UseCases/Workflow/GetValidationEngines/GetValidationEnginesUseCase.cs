using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.UseCases.Workflow.GetValidationEngines;

public sealed class GetValidationEnginesUseCase(
    IPayloadValidationService validationService,
    IContractDialectRegistry? dialectRegistry = null
) : IUseCase<GetValidationEnginesResult, GetValidationEnginesRequest>
{
    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;

    public async Task<Result<GetValidationEnginesResult>> ExecuteAsync(
        GetValidationEnginesRequest request,
        CancellationToken cancellationToken = default)
    {
        var engines = validationService.GetRegisteredEngines();
        var dialects = _dialectRegistry.GetDescriptors();
        return Result<GetValidationEnginesResult>.Success(new GetValidationEnginesResult(engines, dialects));
    }
}
