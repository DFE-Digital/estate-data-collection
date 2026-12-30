using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;

namespace EstateDataCollection.Application.Validation.Dialects;

/// <summary>
/// Default priority-ordered <see cref="IContractDialectRegistry"/> aggregating all DI-discovered
/// <see cref="IContractDialect"/> plugins (ADR 0035).
/// Core contains zero hard-coded domain dialects; plugins register themselves via assembly-anchored DI.
/// </summary>
public sealed class ContractDialectRegistry : IContractDialectRegistry
{
    private readonly IReadOnlyList<IContractDialect> _dialects;
    private readonly IReadOnlyDictionary<string, IContractDialect> _byId;
    private readonly IReadOnlyList<ContractDialectDescriptor> _descriptors;

    /// <summary>
    /// Empty fallback registry used when no <see cref="IContractDialect"/> plugins are registered.
    /// </summary>
    public static IContractDialectRegistry Default { get; } = new ContractDialectRegistry([]);

    public ContractDialectRegistry(IEnumerable<IContractDialect> dialects)
    {
        ArgumentNullException.ThrowIfNull(dialects);

        var deduped = new List<IContractDialect>();
        var byId = new Dictionary<string, IContractDialect>(StringComparer.OrdinalIgnoreCase);

        foreach (var dialect in dialects
                     .Where(d => d is not null and not NullContractDialect && !string.IsNullOrWhiteSpace(d.DialectId))
                     .OrderBy(d => d.Priority)
                     .ThenBy(d => d.DialectId, StringComparer.OrdinalIgnoreCase))
        {
            var id = dialect.DialectId.Trim();
            if (byId.TryAdd(id, dialect))
            {
                deduped.Add(dialect);
            }
        }

        _dialects = deduped;
        _byId = byId;
        _descriptors = deduped.Select(d => d.Descriptor).ToArray();
    }

    public IReadOnlyList<IContractDialect> GetAll() => _dialects;

    public IReadOnlyList<ContractDialectDescriptor> GetDescriptors() => _descriptors;

    public IContractDialect? FindById(string? dialectId)
    {
        if (string.IsNullOrWhiteSpace(dialectId))
        {
            return null;
        }

        return _byId.TryGetValue(dialectId.Trim(), out var dialect) ? dialect : null;
    }

    public IContractDialect? MatchOdcsContract(
        JsonObject contractObj,
        IReadOnlyDictionary<string, JsonNode?> topCustomProperties)
    {
        foreach (var dialect in _dialects)
        {
            if (dialect.MatchesOdcsContract(contractObj, topCustomProperties))
            {
                return dialect;
            }
        }

        return null;
    }

    public IContractDialect? MatchAttachments(DialectAttachmentBag? dialectAttachments)
    {
        if (!dialectAttachments.HasAttachments())
        {
            return null;
        }

        if (FindById(dialectAttachments!.PrimaryDialectId) is { } primary &&
            primary.MatchesAttachments(dialectAttachments))
        {
            return primary;
        }

        foreach (var dialect in _dialects)
        {
            if (dialect.MatchesAttachments(dialectAttachments))
            {
                return dialect;
            }
        }

        return null;
    }

    public IContractDialect? MatchResolvedSchema(ResolvedSchema schema)
    {
        if (FindById(schema.DialectAttachments?.PrimaryDialectId) is { } primary &&
            primary.MatchesResolvedSchema(schema))
        {
            return primary;
        }

        foreach (var dialect in _dialects)
        {
            if (dialect.MatchesResolvedSchema(schema))
            {
                return dialect;
            }
        }

        return null;
    }

    public IContractDialect? MatchJsonSchema(JsonObject rootSchemaObj)
    {
        foreach (var dialect in _dialects)
        {
            if (dialect.MatchesJsonSchema(rootSchemaObj))
            {
                return dialect;
            }
        }

        return null;
    }

    public IContractDialect? MatchAnalysisRequest(ContractConsistencyAnalysisRequest request)
    {
        if (FindById(request.DialectAttachments?.PrimaryDialectId) is { } primary &&
            primary.MatchesAnalysisRequest(request))
        {
            return primary;
        }

        foreach (var dialect in _dialects)
        {
            if (dialect.MatchesAnalysisRequest(request))
            {
                return dialect;
            }
        }

        return null;
    }

    public IContractDialect? MatchValidationOptions(BusinessRuleValidationOptions options)
    {
        if (FindById(options.DialectAttachments?.PrimaryDialectId) is { } primary &&
            primary.MatchesValidationOptions(options))
        {
            return primary;
        }

        foreach (var dialect in _dialects)
        {
            if (dialect.MatchesValidationOptions(options))
            {
                return dialect;
            }
        }

        return null;
    }

    public IContractDialect ResolveOdcsContract(
        JsonObject contractObj,
        IReadOnlyDictionary<string, JsonNode?> topCustomProperties) =>
        MatchOdcsContract(contractObj, topCustomProperties) ?? NullContractDialect.Instance;

    public IContractDialect ResolveAttachments(DialectAttachmentBag? dialectAttachments) =>
        MatchAttachments(dialectAttachments) ?? NullContractDialect.Instance;

    public IContractDialect ResolveResolvedSchema(ResolvedSchema schema) =>
        MatchResolvedSchema(schema) ?? NullContractDialect.Instance;

    public IContractDialect ResolveJsonSchema(JsonObject rootSchemaObj) =>
        MatchJsonSchema(rootSchemaObj) ?? NullContractDialect.Instance;

    public IContractDialect ResolveAnalysisRequest(ContractConsistencyAnalysisRequest request) =>
        MatchAnalysisRequest(request) ?? NullContractDialect.Instance;

    public IContractDialect ResolveValidationOptions(BusinessRuleValidationOptions options) =>
        MatchValidationOptions(options) ?? NullContractDialect.Instance;

    public DialectAttachmentBag? MergeCompanionAttachments(
        DialectAttachmentBag? contractAttachments,
        DialectAttachmentBag? referenceDataAttachments)
    {
        if (!contractAttachments.HasAttachments() && !referenceDataAttachments.HasAttachments())
        {
            return null;
        }

        var matched = MatchAttachments(contractAttachments) ?? MatchAttachments(referenceDataAttachments);
        if (matched is not null)
        {
            return matched.MergeCompanionAttachments(contractAttachments, referenceDataAttachments);
        }

        return DialectAttachmentBag.Merge(contractAttachments, referenceDataAttachments);
    }
}
