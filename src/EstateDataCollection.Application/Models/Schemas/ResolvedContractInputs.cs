using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Models.Schemas;

public sealed record ResolvedContractInputs(
    string? SchemaJson,
    string? RulesJson,
    string? RawOdcsYaml,
    string? ContractId = null,
    string? Version = null,
    SchemaValidationPolicy? ValidationPolicy = null,
    SchemaFilePolicy? FilePolicy = null
);
