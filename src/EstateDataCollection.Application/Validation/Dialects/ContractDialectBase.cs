using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;

namespace EstateDataCollection.Application.Validation.Dialects;

/// <summary>
/// Shared base class for concrete <see cref="IContractDialect"/> plugins (ADR 0035).
/// Mirrors <c>WorkflowStepBase</c> (ADR 0028) and <c>ActorPolicyBase</c> (ADR 0034):
/// provides default priority, automatic <see cref="ContractDialectDescriptor"/> capability discovery,
/// O(1) dialect-attachment matching, and standard companion attachment merging.
/// </summary>
public abstract class ContractDialectBase : IContractDialect
{
    private ContractDialectDescriptor? _cachedDescriptor;

    public abstract string DialectId { get; }

    public virtual int Priority => 100;

    public abstract string DisplayName { get; }

    public virtual string Version => "1.0.0";

    public virtual string Description => string.Empty;

    public virtual ContractDialectDescriptor Descriptor =>
        _cachedDescriptor ??= BuildDescriptor();

    public virtual bool MatchesOdcsContract(
        JsonObject contractObj,
        IReadOnlyDictionary<string, JsonNode?> topCustomProperties) => false;

    public virtual bool MatchesJsonSchema(JsonObject rootSchemaObj) => false;

    public virtual bool MatchesAttachments(DialectAttachmentBag? dialectAttachments) =>
        dialectAttachments?.ContainsDialect(DialectId) == true;

    public virtual bool MatchesResolvedSchema(ResolvedSchema schema) =>
        MatchesAttachments(schema.DialectAttachments);

    public virtual bool MatchesAnalysisRequest(ContractConsistencyAnalysisRequest request) =>
        MatchesAttachments(request.DialectAttachments);

    public virtual bool MatchesValidationOptions(BusinessRuleValidationOptions options) =>
        MatchesAttachments(options.DialectAttachments);

    public virtual DialectAttachmentBag? MergeCompanionAttachments(
        DialectAttachmentBag? contractAttachments,
        DialectAttachmentBag? referenceDataAttachments) =>
        DialectAttachmentBag.Merge(contractAttachments, referenceDataAttachments);

    private ContractDialectDescriptor BuildDescriptor()
    {
        var capabilities = new List<string>(5);
        if (this is IDialectSchemaParser)
        {
            capabilities.Add(ContractDialectCapabilityNames.SchemaParsing);
        }

        if (this is IDialectPolicyProvider)
        {
            capabilities.Add(ContractDialectCapabilityNames.PolicyDefaults);
        }

        if (this is IDialectContractAnalyser)
        {
            capabilities.Add(ContractDialectCapabilityNames.ContractAnalysis);
        }

        if (this is IDialectRuleEvaluator)
        {
            capabilities.Add(ContractDialectCapabilityNames.RuleEvaluation);
        }

        if (this is IDialectEntityExtractor)
        {
            capabilities.Add(ContractDialectCapabilityNames.EntityExtraction);
        }

        var checkSeverities = this is IDialectContractAnalyser analyser && analyser.DefaultCheckSeverities.Count > 0
            ? analyser.DefaultCheckSeverities
            : null;

        return new ContractDialectDescriptor(
            DialectId: DialectId,
            DisplayName: DisplayName,
            Version: Version,
            Description: Description,
            Priority: Priority,
            Capabilities: capabilities,
            DefaultCheckSeverities: checkSeverities);
    }
}
