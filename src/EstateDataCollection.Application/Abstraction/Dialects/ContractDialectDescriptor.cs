using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Abstraction.Dialects;

/// <summary>
/// Canonical capability identifiers surfaced on <see cref="ContractDialectDescriptor.Capabilities"/>
/// for introspection APIs and governance diagnostics.
/// </summary>
public static class ContractDialectCapabilityNames
{
    public const string SchemaParsing = "schema-parsing";
    public const string PolicyDefaults = "policy-defaults";
    public const string ContractAnalysis = "contract-analysis";
    public const string RuleEvaluation = "rule-evaluation";
    public const string EntityExtraction = "entity-extraction";
}

/// <summary>
/// Self-describing metadata for a registered <see cref="IContractDialect"/> plugin,
/// exposed via engine/workflow introspection APIs (<c>GET /api/contracts/engines</c>, <c>GET /api/workflows</c>).
/// </summary>
public sealed record ContractDialectDescriptor(
    string DialectId,
    string DisplayName,
    string Version,
    string Description,
    int Priority,
    IReadOnlyList<string> Capabilities,
    IReadOnlyDictionary<string, AnalyserCheckSeverity>? DefaultCheckSeverities = null);

/// <summary>
/// Optional CEL root identifier aliases contributed by a contract dialect for static AST analysis
/// (e.g. root payload aliases, enclosing parent aliases, and non-schema metadata roots).
/// </summary>
public sealed record ContractDialectCelScopeInfo(
    IReadOnlySet<string> RootPayloadAliases,
    IReadOnlySet<string> EnclosingParentAliases,
    IReadOnlySet<string> ExternalMetadataRoots);
