using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Models.Schemas;

/// <summary>
/// Represents a candidate contract bundle read from the staging/draft schema blob container
/// (supporting paired .schema.json + .rules.json, direct .odcs.yaml contracts, companion .reference-data.yaml, and optional .meta.json).
/// </summary>
public sealed record DraftSchemaArtifact(
    string TriggerBlobPath,
    string? SchemaName,
    int? Version,
    string? RawSchemaJson,
    string? RawRulesJson,
    string? RawOdcsYaml,
    IReadOnlyList<string> SampleValidFixtures,
    IReadOnlyList<string> SampleInvalidFixtures,
    IReadOnlyList<string> ConsumedDraftBlobPaths,
    bool IsIgnoredCompanionBlob = false,
    SchemaIdentifierConfig? IdentifierConfig = null,
    string Group = ContractGroupNames.Default,
    string? PathSemanticVersion = null)
{
    public string? RawReferenceDataYaml { get; init; }
    public SchemaValidationPolicy? SidecarValidationPolicy { get; init; }
    public SchemaFilePolicy? SidecarFilePolicy { get; init; }
}
