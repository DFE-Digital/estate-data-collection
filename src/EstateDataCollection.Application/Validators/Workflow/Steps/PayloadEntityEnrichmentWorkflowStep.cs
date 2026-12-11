using System.Diagnostics;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Application.Validators.Workflow.ContextItems;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Validators.Workflow.Steps;

/// <summary>
/// Opt-in workflow step that extracts payload-wide estate entity lookup collections
/// (<c>valid_site_ids</c>, <c>valid_block_ids</c>, <c>valid_evidence_ids</c>) into both a typed
/// <see cref="PayloadEntitiesContextItem"/> and ambient rule variables (ADR 0028).
/// </summary>
public sealed class PayloadEntityEnrichmentWorkflowStep : WorkflowStepBase
{
    public const string Address = "payload-entity-enrichment";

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
        var swStart = Stopwatch.GetTimestamp();

        var stepResult = await SubmissionExecutionScope.StepAsync(
            ProcessDescriptor,
            () =>
            {
                var rootNode = ResolvePayloadRoot(context);
                var extracted = ExtractEntities(rootNode);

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
                    extracted.ValidEvidenceIds.Count)));

        var elapsedMs = (long)Stopwatch.GetElapsedTime(swStart).TotalMilliseconds;

        if (stepResult.IsFailure)
        {
            context.EngineTraces.Add(new ValidationEngineTrace(
                Descriptor: EngineDescriptor,
                Outcome: SubmissionProcessOutcome.Failed,
                ItemsEvaluated: 0,
                ViolationCount: 1,
                DurationMs: elapsedMs,
                Summary: stepResult.Error.Description ?? stepResult.Error.Code,
                RuntimeAddress: stepContext.RuntimeAddress));
            return stepResult.Error;
        }

        var entities = stepResult.Value;
        var summary = WorkflowMessages.ExtractedPayloadEntitiesSummary(
            entities.ValidSiteIds.Count,
            entities.ValidBlockIds.Count,
            entities.ValidEvidenceIds.Count);

        context.EngineTraces.Add(new ValidationEngineTrace(
            Descriptor: EngineDescriptor,
            Outcome: SubmissionProcessOutcome.Succeeded,
            ItemsEvaluated: entities.ValidSiteIds.Count + entities.ValidBlockIds.Count + entities.ValidEvidenceIds.Count,
            ViolationCount: 0,
            DurationMs: elapsedMs,
            Summary: summary,
            RuntimeAddress: stepContext.RuntimeAddress));

        return new WorkflowStepOutcome(Succeeded: true, Summary: summary);
    }

    private static JsonNode? ResolvePayloadRoot(WorkflowContext context)
    {
        var rawJson = context.TryGetItem<PayloadContextItem>(out var payloadItem)
            ? payloadItem.RawPayloadJson
            : context.RawPayloadJson;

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

    private static PayloadEntitiesContextItem ExtractEntities(JsonNode? rootNode)
    {
        var siteIds = new List<string>();
        var siteIdSet = new HashSet<string>(StringComparer.Ordinal);
        var blockIds = new List<string>();
        var blockIdSet = new HashSet<string>(StringComparer.Ordinal);
        var evidenceIds = new List<string>();
        var evidenceIdSet = new HashSet<string>(StringComparer.Ordinal);

        if (rootNode is not null)
        {
            if (rootNode["sites"] is JsonArray sites)
            {
                foreach (var site in sites)
                {
                    AddIfPresent(site?["id"]?.GetValue<string>(), siteIds, siteIdSet);
                    AddIfPresent(site?["name"]?.GetValue<string>(), siteIds, siteIdSet);

                    if (site?["blocks"] is JsonArray blocks)
                    {
                        foreach (var block in blocks)
                        {
                            AddIfPresent(block?["id"]?.GetValue<string>(), blockIds, blockIdSet);
                            AddIfPresent(block?["name"]?.GetValue<string>(), blockIds, blockIdSet);
                        }
                    }
                }
            }

            if (rootNode["evidence"] is JsonArray evidenceList)
            {
                foreach (var evidence in evidenceList)
                {
                    AddIfPresent(evidence?["id"]?.GetValue<string>(), evidenceIds, evidenceIdSet);
                }
            }
        }

        return new PayloadEntitiesContextItem(siteIds, blockIds, evidenceIds);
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
