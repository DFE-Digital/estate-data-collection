using EstateDataCollection.Application.Abstraction.Dialects;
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
    SchemaErrorReport? ErrorReport = null)
{
    /// <summary>
    /// Typed opaque dialect-specific metadata/attachments extracted by a matching <see cref="IContractDialect"/> plugin.
    /// Keeps core schema resolution 100% agnostic of any domain/envelope DSL.
    /// </summary>
    public DialectAttachmentBag? DialectAttachments { get; init; }
}
