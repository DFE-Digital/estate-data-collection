using System.Text.Json.Nodes;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Abstraction.Dialects.Capabilities;

/// <summary>
/// Opt-in dialect capability for ODCS schema generation enrichment, dialect attachment extraction,
/// companion reference-data YAML parsing, file policy enrichment, and external schema metadata precedence.
/// </summary>
public interface IDialectSchemaParser
{
    /// <summary>
    /// When true, optional ODCS properties emit non-nullable JSON Schema types (requiring omission rather than JSON null).
    /// </summary>
    bool UseNonNullableOptionalProperties => false;

    /// <summary>
    /// Optional schema-generation hook invoked for each object node emitted by <c>OdcsContractParser</c>.
    /// </summary>
    void EnrichParsedSchemaNode(
        string? propertyName,
        JsonObject generatedNode,
        IReadOnlyDictionary<string, JsonNode?> topCustomProperties)
    {
    }

    /// <summary>
    /// Extracts typed opaque dialect-specific contract attachments from a parsed ODCS contract AST.
    /// </summary>
    DialectAttachmentBag? ExtractContractAttachments(
        JsonObject contractObj,
        JsonObject selectedSchemaObj,
        IReadOnlyDictionary<string, JsonNode?> topCustomProperties,
        bool hasNonStandardDateFormat) => null;

    /// <summary>
    /// Attempts to parse a companion reference-data YAML document into a typed <see cref="DialectAttachmentBag"/>.
    /// </summary>
    bool TryParseReferenceData(
        JsonObject documentObj,
        string rawYaml,
        out DialectAttachmentBag attachments)
    {
        attachments = DialectAttachmentBag.Empty;
        return false;
    }

    /// <summary>
    /// When true during draft ingestion, ODCS contract id/version take precedence over an accompanying
    /// shared collection-agnostic external JSON Schema's <c>$id</c>/version.
    /// </summary>
    bool PreferOdcsMetadataOverExternalSchema(
        string? externalJsonSchemaId,
        DialectAttachmentBag? dialectAttachments) => false;

    /// <summary>
    /// Optional file-policy enrichment hook invoked during ODCS parsing (e.g. mapping dialect tags to file categories
    /// and attaching default <see cref="FileManifestBinding"/>).
    /// </summary>
    SchemaFilePolicy? EnrichFilePolicy(
        SchemaFilePolicy? filePolicy,
        IReadOnlyDictionary<string, JsonNode?> topCustomProperties) => filePolicy;
}
