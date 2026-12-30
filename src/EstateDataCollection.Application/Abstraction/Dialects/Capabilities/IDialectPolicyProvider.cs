using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Abstraction.Dialects.Capabilities;

/// <summary>
/// Opt-in dialect capability supplying declarative Tier-1 defaults (identifier config, keyed array merge rules,
/// server envelope stamping policy, server binding tokens, and file manifest binding) when a schema does not
/// explicitly override them.
/// </summary>
public interface IDialectPolicyProvider
{
    SchemaIdentifierConfig? GetDefaultIdentifierConfig(
        ResolvedSchema? schema = null,
        DialectAttachmentBag? dialectAttachments = null) => null;

    IReadOnlyList<KeyedArrayMergeRule> GetDefaultKeyedArrayMergeRules(ResolvedSchema? schema = null) => [];

    ServerEnvelopePolicy? GetDefaultServerEnvelopePolicy(ResolvedSchema? schema = null) => null;

    IReadOnlyDictionary<string, string?> GetServerBindingTokens(ResolvedSchema schema) =>
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    FileManifestBinding? GetDefaultFileManifestBinding(ResolvedSchema? schema = null) => null;
}
