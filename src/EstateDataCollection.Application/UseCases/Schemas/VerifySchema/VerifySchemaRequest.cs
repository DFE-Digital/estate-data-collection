using System.Text.Json.Nodes;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.UseCases.Schemas.VerifySchema;

public sealed record VerifySchemaRequest(
    string? SchemaJson,
    IReadOnlyList<string> SampleValidFixtures,
    IReadOnlyList<string> SampleInvalidFixtures,
    string? RulesJson = null,
    string? OdcsYaml = null,
    string? FileName = null,
    SchemaIdentifierConfig? IdentifierConfig = null,
    SchemaValidationPolicy? ValidationPolicy = null,
    IReadOnlyDictionary<string, JsonNode?>? AmbientFixtures = null,
    string? Group = null,
    SchemaFilePolicy? FilePolicy = null
)
{
    public string? ReferenceDataYaml { get; init; }
    public SchemaValidationPolicyPatch? ValidationPolicyPatch { get; init; }
}
