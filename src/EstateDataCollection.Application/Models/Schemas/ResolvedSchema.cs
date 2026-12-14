using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Domain.Schema;
using Json.Schema;

namespace EstateDataCollection.Application.Models.Schemas;

public sealed record ResolvedSchema(
    SchemaMetadata Metadata,
    JsonSchema Schema,
    IReadOnlyList<BusinessRule>? Rules = null,
    string? RawRulesJson = null,
    IReadOnlyList<string>? ValidFixtures = null,
    IReadOnlyList<string>? InvalidFixtures = null,
    SchemaErrorReport? ErrorReport = null
);
