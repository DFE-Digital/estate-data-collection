using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.UseCases.Schemas.SubmitSchema;

public sealed record SubmitSchemaRequest(
    string SchemaName,
    int Version,
    string SchemaJson,
    IReadOnlyList<string>? SampleValidFixtures = null,
    IReadOnlyList<string>? SampleInvalidFixtures = null,
    string? RulesJson = null,
    string? OdcsYaml = null,
    string? FileName = null,
    SchemaIdentifierConfig? IdentifierConfig = null,
    SchemaValidationPolicy? ValidationPolicy = null,
    string? Group = null,
    string? SemanticVersion = null,
    SchemaFilePolicy? FilePolicy = null
)
{
    public string? ReferenceDataYaml { get; init; }
    public SchemaValidationPolicyPatch? ValidationPolicyPatch { get; init; }
}
