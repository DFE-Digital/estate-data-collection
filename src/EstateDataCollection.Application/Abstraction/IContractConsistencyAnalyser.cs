using EstateDataCollection.Application.Models;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Validators.Logic;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Abstraction;

public interface IContractConsistencyAnalyser : IApplication
{
    WorkflowEngineDescriptor Descriptor { get; }

    ContractConsistencyReport Analyse(
        string? rawSchemaJson,
        IReadOnlyList<BusinessRule>? rules);

    ContractConsistencyReport Analyse(
        string? rawSchemaJson,
        IReadOnlyList<BusinessRule>? rules,
        ContractAnalyserProfile? profile,
        SchemaValidationPolicy? validationPolicy = null,
        ValidationOptions? validationOptions = null,
        ContractGroupProfile? groupProfile = null)
    {
        return Analyse(rawSchemaJson, rules);
    }
}
