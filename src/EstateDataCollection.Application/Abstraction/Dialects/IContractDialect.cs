using System.Text.Json.Nodes;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;

namespace EstateDataCollection.Application.Abstraction.Dialects;

/// <summary>
/// Core contract for a pluggable contract dialect plugin (ADR 0035).
/// Keeps core platform layers (<c>Common</c>, <c>Domain</c>, <c>Application</c>, <c>Infrastructure</c>)
/// 100% agnostic with zero compile-time references to any specific survey or envelope DSL.
/// <para>
/// Concrete dialects should inherit from <c>ContractDialectBase</c> and opt into only the capability
/// interfaces they require (<see cref="Capabilities.IDialectSchemaParser"/>,
/// <see cref="Capabilities.IDialectPolicyProvider"/>, <see cref="Capabilities.IDialectContractAnalyser"/>,
/// <see cref="Capabilities.IDialectRuleEvaluator"/>, <see cref="Capabilities.IDialectEntityExtractor"/>).
/// </para>
/// </summary>
public interface IContractDialect
{
    /// <summary>
    /// Globally unique, stable, case-insensitive dialect identifier (e.g. <c>edc-survey-envelope-v1</c>).
    /// </summary>
    string DialectId { get; }

    /// <summary>
    /// Deterministic evaluation priority (lower values are evaluated first).
    /// Mirrors <c>IActorPolicy.Priority</c> and <c>ISecurityGuard.Priority</c> (ADR 0034).
    /// </summary>
    int Priority { get; }

    /// <summary>
    /// Self-describing metadata surfaced by introspection endpoints and diagnostics.
    /// </summary>
    ContractDialectDescriptor Descriptor { get; }

    bool MatchesOdcsContract(JsonObject contractObj, IReadOnlyDictionary<string, JsonNode?> topCustomProperties);

    bool MatchesJsonSchema(JsonObject rootSchemaObj);

    bool MatchesAttachments(DialectAttachmentBag? dialectAttachments);

    bool MatchesResolvedSchema(ResolvedSchema schema);

    bool MatchesAnalysisRequest(ContractConsistencyAnalysisRequest request);

    bool MatchesValidationOptions(BusinessRuleValidationOptions options);

    /// <summary>
    /// Merges companion reference-data attachments into contract attachments (e.g. hydrating external catalogues).
    /// </summary>
    DialectAttachmentBag? MergeCompanionAttachments(
        DialectAttachmentBag? contractAttachments,
        DialectAttachmentBag? referenceDataAttachments);
}

/// <summary>
/// Central priority-ordered registry of available <see cref="IContractDialect"/> plugins.
/// Supports both nullable <c>Match*</c> lookups and non-null Null-Object <c>Resolve*</c> lookups
/// (returning <c>NullContractDialect.Instance</c> when no dialect matches).
/// </summary>
public interface IContractDialectRegistry
{
    IReadOnlyList<IContractDialect> GetAll();

    IReadOnlyList<ContractDialectDescriptor> GetDescriptors();

    IContractDialect? FindById(string? dialectId);

    IContractDialect? MatchOdcsContract(JsonObject contractObj, IReadOnlyDictionary<string, JsonNode?> topCustomProperties);

    IContractDialect? MatchAttachments(DialectAttachmentBag? dialectAttachments);

    IContractDialect? MatchResolvedSchema(ResolvedSchema schema);

    IContractDialect? MatchJsonSchema(JsonObject rootSchemaObj);

    IContractDialect? MatchAnalysisRequest(ContractConsistencyAnalysisRequest request);

    IContractDialect? MatchValidationOptions(BusinessRuleValidationOptions options);

    IContractDialect ResolveOdcsContract(JsonObject contractObj, IReadOnlyDictionary<string, JsonNode?> topCustomProperties);

    IContractDialect ResolveAttachments(DialectAttachmentBag? dialectAttachments);

    IContractDialect ResolveResolvedSchema(ResolvedSchema schema);

    IContractDialect ResolveJsonSchema(JsonObject rootSchemaObj);

    IContractDialect ResolveAnalysisRequest(ContractConsistencyAnalysisRequest request);

    IContractDialect ResolveValidationOptions(BusinessRuleValidationOptions options);

    DialectAttachmentBag? MergeCompanionAttachments(
        DialectAttachmentBag? contractAttachments,
        DialectAttachmentBag? referenceDataAttachments);
}

/// <summary>
/// Convenience helpers for querying opt-in capability interfaces on an <see cref="IContractDialect"/>.
/// </summary>
public static class ContractDialectCapabilityExtensions
{
    public static TCapability? AsCapability<TCapability>(this IContractDialect? dialect)
        where TCapability : class =>
        dialect as TCapability;

    public static bool TryGetCapability<TCapability>(
        this IContractDialect? dialect,
        out TCapability? capability)
        where TCapability : class
    {
        if (dialect is TCapability matched)
        {
            capability = matched;
            return true;
        }

        capability = null;
        return false;
    }
}
