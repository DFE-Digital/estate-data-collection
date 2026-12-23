using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Models.Schemas;

public sealed record ParsedOdcsContract(
    string? ContractId,
    string? Name,
    string? Version,
    string GeneratedSchemaJson,
    string? GeneratedRulesJson,
    IReadOnlyList<BusinessRule> ExtractedRules,
    SchemaValidationPolicy? ValidationPolicy = null,
    SchemaFilePolicy? FilePolicy = null
);
