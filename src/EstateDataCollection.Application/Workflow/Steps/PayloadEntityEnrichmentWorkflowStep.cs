using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Dialects.Contexts;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Workflow.Steps;

/// <summary>
/// Opt-in workflow step that extracts payload-wide estate entity lookup collections
/// (<c>valid_site_ids</c>, <c>valid_block_ids</c>, <c>valid_evidence_ids</c>) into both a typed
/// <see cref="PayloadEntitiesContextItem"/> and ambient rule variables (ADR 0028).
/// </summary>
public sealed class PayloadEntityEnrichmentWorkflowStep(
    IContractDialectRegistry? dialectRegistry = null
) : WorkflowStepBase
{
    public const string Address = "payload-entity-enrichment";

    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;

    public override string StepName => Address;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.PayloadEntityEnrichment;

    public override WorkflowEngineDescriptor EngineDescriptor =>
        new(
            Address,
            WorkflowMessages.PayloadEntityDisplayName,
            ValidationEngineKinds.ContextEnrichment,
            WorkflowMessages.PayloadEntityDescription);

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var stepResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            () =>
            {
                var rootNode = ResolvePayloadRoot(context);
                var dialect = _dialectRegistry.ResolveResolvedSchema(context.Schema);
                var manifestBinding = context.Schema.Metadata.FilePolicy?.ManifestBinding;
                var extracted = ExtractEntities(rootNode, dialect.AsCapability<IDialectEntityExtractor>(), manifestBinding);

                context.SetItem(extracted);
                InjectAmbientCollections(context, extracted);

                return Task.FromResult(Result<PayloadEntitiesContextItem>.Success(extracted));
            },
            extracted => new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Succeeded,
                ItemCount: extracted.ValidSiteIds.Count + extracted.ValidBlockIds.Count + extracted.ValidEvidenceIds.Count,
                Summary: WorkflowMessages.ExtractedPayloadEntitiesSummary(
                    extracted.ValidSiteIds.Count,
                    extracted.ValidBlockIds.Count,
                    extracted.ValidEvidenceIds.Count)),
            runtimeAddress: stepContext.RuntimeAddress);

        if (stepResult.IsFailure)
        {
            return stepResult.Error;
        }

        var entities = stepResult.Value;
        var summary = WorkflowMessages.ExtractedPayloadEntitiesSummary(
            entities.ValidSiteIds.Count,
            entities.ValidBlockIds.Count,
            entities.ValidEvidenceIds.Count);

        return new WorkflowStepOutcome(
            Succeeded: true,
            Summary: summary,
            ItemsEvaluated: entities.ValidSiteIds.Count + entities.ValidBlockIds.Count + entities.ValidEvidenceIds.Count,
            ViolationCount: 0);
    }

    private static JsonNode? ResolvePayloadRoot(WorkflowContext context)
    {
        if (context.TryGetItem<PayloadContextItem>(out var payloadItem))
        {
            return payloadItem.TryGetOrParseNode(out var cachedNode, out _) ? cachedNode : null;
        }

        var rawJson = context.RawPayloadJson;
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(rawJson);
        }
        catch
        {
            return null;
        }
    }

    private static PayloadEntitiesContextItem ExtractEntities(
        JsonNode? rootNode,
        IDialectEntityExtractor? entityExtractor,
        FileManifestBinding? manifestBinding)
    {
        var siteIds = new List<string>();
        var siteIdSet = new HashSet<string>(StringComparer.Ordinal);
        var blockIds = new List<string>();
        var blockIdSet = new HashSet<string>(StringComparer.Ordinal);
        var evidenceIds = new List<string>();
        var evidenceIdSet = new HashSet<string>(StringComparer.Ordinal);

        if (rootNode is not JsonObject rootObj)
        {
            return new PayloadEntitiesContextItem(siteIds, blockIds, evidenceIds);
        }

        if (rootObj["sites"] is JsonArray sites)
        {
            foreach (var site in sites)
            {
                if (site is not JsonObject siteObj)
                {
                    continue;
                }

                AddIfPresent(TryGetStringValue(siteObj["id"]), siteIds, siteIdSet);
                AddIfPresent(TryGetStringValue(siteObj["name"]), siteIds, siteIdSet);

                if (siteObj["blocks"] is JsonArray blocks)
                {
                    foreach (var block in blocks)
                    {
                        if (block is not JsonObject blockObj)
                        {
                            continue;
                        }

                        AddIfPresent(TryGetStringValue(blockObj["id"]), blockIds, blockIdSet);
                        AddIfPresent(TryGetStringValue(blockObj["name"]), blockIds, blockIdSet);
                    }
                }
            }
        }

        if (rootObj["evidence"] is JsonArray evidenceList)
        {
            foreach (var evidence in evidenceList)
            {
                if (evidence is not JsonObject evidenceObj)
                {
                    continue;
                }

                AddIfPresent(TryGetStringValue(evidenceObj["id"]), evidenceIds, evidenceIdSet);
            }
        }

        // Generic declarative FileManifestBinding extraction (works for any schema/attachments array)
        if (manifestBinding is not null &&
            SchemaIdentifierConfig.TryParsePointerSegments(manifestBinding.Normalise().ArrayPointer, out var manifestSegs))
        {
            JsonNode? cursor = rootObj;
            foreach (var seg in manifestSegs)
            {
                cursor = cursor is JsonObject curObj && curObj.TryGetPropertyValue(seg, out var next) ? next : null;
            }

            if (cursor is JsonArray manifestArr)
            {
                var propName = manifestBinding.Normalise().FileIdProperty;
                foreach (var itemObj in manifestArr.OfType<JsonObject>())
                {
                    AddIfPresent(TryGetStringValue(itemObj[propName]), evidenceIds, evidenceIdSet);
                }
            }
        }

        // Pluggable dialect-specific entity extraction (e.g. EDC v1.1.0 entities[] & evidence[].evidenceId)
        entityExtractor?.ExtractPayloadEntities(new PayloadEntityExtractionContext(
            rootObj,
            id => AddIfPresent(id, siteIds, siteIdSet),
            id => AddIfPresent(id, blockIds, blockIdSet),
            id => AddIfPresent(id, evidenceIds, evidenceIdSet)));

        return new PayloadEntitiesContextItem(siteIds, blockIds, evidenceIds);
    }

    private static string? TryGetStringValue(JsonNode? node)
    {
        return node is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : null;
    }

    private static void AddIfPresent(string? value, List<string> orderedList, HashSet<string> seen)
    {
        if (value is not null && seen.Add(value))
        {
            orderedList.Add(value);
        }
    }

    private static void InjectAmbientCollections(WorkflowContext context, PayloadEntitiesContextItem entities)
    {
        context.AmbientContext["valid_site_ids"] = ToJsonArray(entities.ValidSiteIds);
        context.AmbientContext["valid_block_ids"] = ToJsonArray(entities.ValidBlockIds);
        context.AmbientContext["valid_evidence_ids"] = ToJsonArray(entities.ValidEvidenceIds);
    }

    private static JsonArray ToJsonArray(IReadOnlyList<string> values)
    {
        var arr = new JsonArray();
        foreach (var value in values)
        {
            arr.Add(value);
        }
        return arr;
    }
}
