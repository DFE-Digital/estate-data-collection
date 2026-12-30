using System.ComponentModel.DataAnnotations;
using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Abstraction.Dialects;

/// <summary>
/// Strict domain enum for opt-in <see cref="IContractDialect"/> capability contracts (ADR 0024 / ADR 0035).
/// </summary>
public enum ContractDialectCapability
{
    [Display(Name = "Schema Parsing", Description = "Parses dialect-specific ODCS custom properties and companion files.")]
    SchemaParsing,

    [Display(Name = "Policy Defaults", Description = "Supplies default keyed merge, server envelope, and file manifest policies.")]
    PolicyDefaults,

    [Display(Name = "Contract Analysis", Description = "Contributes dialect-specific static consistency checks and CEL root aliases.")]
    ContractAnalysis,

    [Display(Name = "Rule Evaluation", Description = "Evaluates dialect-specific dynamic validation rules and severity downgrades.")]
    RuleEvaluation,

    [Display(Name = "Entity Extraction", Description = "Extracts ambient entity identifiers for cross-reference rule evaluation.")]
    EntityExtraction
}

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

    public static bool TryParse(string? name, out ContractDialectCapability capability)
    {
        switch (name?.Trim().ToLowerInvariant())
        {
            case SchemaParsing:
                capability = ContractDialectCapability.SchemaParsing;
                return true;
            case PolicyDefaults:
                capability = ContractDialectCapability.PolicyDefaults;
                return true;
            case ContractAnalysis:
                capability = ContractDialectCapability.ContractAnalysis;
                return true;
            case RuleEvaluation:
                capability = ContractDialectCapability.RuleEvaluation;
                return true;
            case EntityExtraction:
                capability = ContractDialectCapability.EntityExtraction;
                return true;
            default:
                capability = default;
                return false;
        }
    }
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
    IReadOnlyDictionary<string, AnalyserCheckSeverity>? DefaultCheckSeverities = null)
{
    /// <summary>
    /// Typed <see cref="Node{TEnum}"/> projection of <see cref="Capabilities"/> conforming to ADR 0024.
    /// </summary>
    public IReadOnlyList<Node<ContractDialectCapability>> CapabilityNodes =>
        Capabilities
            .Select(c => ContractDialectCapabilityNames.TryParse(c, out var parsed) ? (Node<ContractDialectCapability>)parsed : null)
            .Where(n => n is not null)
            .Cast<Node<ContractDialectCapability>>()
            .ToArray();

    /// <summary>
    /// Typed <see cref="Node{TEnum}"/> projection of <see cref="DefaultCheckSeverities"/> conforming to ADR 0024.
    /// </summary>
    public IReadOnlyDictionary<string, Node<AnalyserCheckSeverity>> DefaultCheckSeverityNodes =>
        DefaultCheckSeverities is { Count: > 0 }
            ? DefaultCheckSeverities.ToDictionary(
                kvp => kvp.Key,
                kvp => (Node<AnalyserCheckSeverity>)kvp.Value,
                StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, Node<AnalyserCheckSeverity>>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Optional CEL root identifier aliases contributed by a contract dialect for static AST analysis
/// (e.g. root payload aliases, enclosing parent aliases, and non-schema metadata roots).
/// </summary>
public sealed record ContractDialectCelScopeInfo(
    IReadOnlySet<string> RootPayloadAliases,
    IReadOnlySet<string> EnclosingParentAliases,
    IReadOnlySet<string> ExternalMetadataRoots);
