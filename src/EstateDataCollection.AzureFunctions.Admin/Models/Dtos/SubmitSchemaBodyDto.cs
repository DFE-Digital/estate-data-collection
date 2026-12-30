using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.AzureFunctions.Admin.Models.Dtos;

public record SubmitSchemaBodyDto(
    string? SchemaJson = null,
    IReadOnlyList<string>? SampleValidFixtures = null,
    IReadOnlyList<string>? SampleInvalidFixtures = null,
    string? RulesJson = null,
    string? OdcsYaml = null,
    string? FileName = null,
    SchemaIdentifierConfig? IdentifierConfig = null,
    SchemaValidationPolicy? ValidationPolicy = null,
    string? Group = null,
    string? SemanticVersion = null,
    SchemaFilePolicy? FilePolicy = null,
    string? ReferenceDataYaml = null);
