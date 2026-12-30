using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.UseCases.Submissions;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Workflow.Steps;

public sealed class CrossSubmissionEnrichmentWorkflowStep(
    IIdentifierIndexRepository indexRepository,
    ISchemaRegistry? schemaRegistry = null,
    IContractDialectRegistry? dialectRegistry = null
) : WorkflowStepBase
{
    public const string Address = "cross-submission-enrichment";

    private readonly IIdentifierIndexRepository _indexRepository =
        indexRepository ?? throw new ArgumentNullException(nameof(indexRepository));
    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;

    public override string StepName => Address;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.CrossSubmissionEnrichment;

    public override WorkflowEngineDescriptor EngineDescriptor =>
        new(
            Address,
            WorkflowMessages.CrossSubmissionDisplayName,
            ValidationEngineKinds.ContextEnrichment,
            WorkflowMessages.CrossSubmissionDescription);

    public override StepRunDecision CanRun(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext)
    {
        var baseDecision = base.CanRun(context, stepContext);
        if (!baseDecision.Allowed)
        {
            return baseDecision;
        }

        if (TryExtractFixtureCrossSubmission(context.AmbientFixtures, out _))
        {
            return StepRunDecision.Allow();
        }

        if (context.ExtractedIdentifier is not { } extractedId || string.IsNullOrWhiteSpace(extractedId.Value))
        {
            return StepRunDecision.Skip(WorkflowMessages.SkippedNoIdentifierExtracted);
        }

        return StepRunDecision.Allow();
    }

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        // 1. Offline / Verify dry-run fixture injection
        if (TryExtractFixtureCrossSubmission(context.AmbientFixtures, out var fixtureCrossObj))
        {
            var outcome = await ExecutionScope.StepAsync(
                ProcessDescriptor,
                () =>
                {
                    InjectCrossSubmissionAmbient(context, fixtureCrossObj!);
                    var draftIds = ExtractDraftIdsFromFixture(fixtureCrossObj!);
                    return Task.FromResult(Result<EnrichmentEvalSummary>.Success(
                        new EnrichmentEvalSummary(
                            SiblingCount: ExtractSubmissionCount(fixtureCrossObj!),
                            DraftIds: draftIds,
                            Summary: WorkflowMessages.InjectedCrossSubmissionFixture)));
                },
                eval => new ProcessStepDetails(
                    Outcome: SubmissionProcessOutcome.Succeeded,
                    ItemCount: eval.SiblingCount,
                    Summary: eval.Summary),
                runtimeAddress: stepContext.RuntimeAddress);

            if (outcome.IsFailure)
            {
                return outcome.Error;
            }

            return ApplyDraftPolicy(context, outcome.Value);
        }

        // 2. Live identifier-index lookup across sibling submissions
        var extractedId = context.ExtractedIdentifier!.Value;
        var stepResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            async () =>
            {
                var entriesResult = await _indexRepository.GetEntriesAsync(extractedId.Type, extractedId.Value, cancellationToken);
                if (entriesResult is null)
                {
                    return Result<EnrichmentEvalSummary>.Failure(
                        Error.Failure(ErrorCodes.StorageReadFailed, new { Message = WorkflowMessages.CrossSubmissionLookupFailed }));
                }

                if (entriesResult.IsFailure)
                {
                    return Result<EnrichmentEvalSummary>.Failure(entriesResult.Error);
                }

                var currentId = context.SubmissionId ?? Guid.Empty;
                string? currentOwnerOrgKey = null;
                if (context.TryGetItem<ActorContextItem>(out var actorItem) &&
                    actorItem?.Actor is { IsAuthenticated: true })
                {
                    currentOwnerOrgKey = actorItem.Actor.OrganisationKey;
                }

                if (string.IsNullOrWhiteSpace(currentOwnerOrgKey) &&
                    context.TryGetItem<SubmissionSessionContextItem>(out var sessionItem))
                {
                    currentOwnerOrgKey = sessionItem?.Session?.OwnerOrgKey;
                }

                var siblings = entriesResult.Value
                    .Where(e => e.SubmissionId != currentId)
                    .Where(e => string.IsNullOrWhiteSpace(currentOwnerOrgKey) ||
                                (!string.IsNullOrWhiteSpace(e.OwnerOrgKey) &&
                                 string.Equals(e.OwnerOrgKey, currentOwnerOrgKey, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(e => e.UpdatedAtUtc)
                    .ToList();

                var knownSiteIds = new HashSet<string>(StringComparer.Ordinal);
                var knownBlockIds = new HashSet<string>(StringComparer.Ordinal);
                var knownEvidenceIds = new HashSet<string>(StringComparer.Ordinal);
                var draftIds = new List<string>();
                var submissionsArray = new JsonArray();
                var bySchemaObj = new JsonObject();

                var siblingMergeRuleCache = new Dictionary<(string SchemaName, int SchemaVersion), IReadOnlyList<KeyedArrayMergeRule>?>();

                foreach (var entry in siblings)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    IReadOnlyList<KeyedArrayMergeRule>? siblingKeyedRules = null;
                    if (entry.Status == SubmissionLifecycleState.Draft && schemaRegistry is not null)
                    {
                        var cacheKey = (entry.SchemaName, entry.SchemaVersion);
                        if (!siblingMergeRuleCache.TryGetValue(cacheKey, out siblingKeyedRules))
                        {
                            var siblingSchema = await schemaRegistry.GetExplicitSchemaAsync(
                                entry.SchemaName,
                                entry.SchemaVersion,
                                cancellationToken);
                            if (siblingSchema is { IsSuccess: true, Value: not null })
                            {
                                var provider = SubmissionDraftPolicyHelper.ResolvePolicyProvider(_dialectRegistry, siblingSchema.Value);
                                siblingKeyedRules = SubmissionDraftPolicyHelper.ResolveKeyedMergeRules(
                                    siblingSchema.Value.Metadata.EffectiveValidationPolicy,
                                    provider,
                                    siblingSchema.Value);
                            }

                            siblingMergeRuleCache[cacheKey] = siblingKeyedRules;
                        }
                    }

                    var payloadResult = siblingKeyedRules is { Count: > 0 }
                        ? await _indexRepository.ReadSiblingPayloadAsync(entry, siblingKeyedRules, cancellationToken)
                        : await _indexRepository.ReadSiblingPayloadAsync(entry, cancellationToken);
                    if (payloadResult is null || payloadResult.IsFailure || string.IsNullOrWhiteSpace(payloadResult.Value))
                    {
                        continue;
                    }

                    JsonNode? parsedPayload;
                    try
                    {
                        parsedPayload = JsonNode.Parse(payloadResult.Value);
                    }
                    catch
                    {
                        continue;
                    }

                    if (parsedPayload is null)
                    {
                        continue;
                    }

                    var isDraft = entry.Status == SubmissionLifecycleState.Draft;
                    if (isDraft)
                    {
                        draftIds.Add(entry.SubmissionId.ToString());
                    }

                    var siteIdsForSibling = new JsonArray();
                    var blockIdsForSibling = new JsonArray();
                    HarvestEstateEntities(parsedPayload, siteIdsForSibling, blockIdsForSibling, knownSiteIds, knownBlockIds, knownEvidenceIds);

                    var siblingObj = new JsonObject
                    {
                        ["submissionId"] = entry.SubmissionId.ToString(),
                        ["schemaName"] = entry.SchemaName,
                        ["schemaVersion"] = entry.SchemaVersion,
                        ["status"] = entry.Status.ToString(),
                        ["updatedAtUtc"] = entry.UpdatedAtUtc.ToString("O"),
                        ["siteIds"] = siteIdsForSibling,
                        ["blockIds"] = blockIdsForSibling,
                        ["payload"] = parsedPayload
                    };

                    submissionsArray.Add(siblingObj);

                    // Keep the newest submission per schema name in by_schema for clean O(1) lookup
                    if (!bySchemaObj.ContainsKey(entry.SchemaName))
                    {
                        bySchemaObj[entry.SchemaName] = siblingObj.DeepClone();
                    }
                }

                var crossObj = new JsonObject
                {
                    ["identifierType"] = extractedId.Type,
                    ["identifierValue"] = extractedId.Value,
                    ["known_site_ids"] = ToJsonArray(knownSiteIds),
                    ["known_block_ids"] = ToJsonArray(knownBlockIds),
                    ["known_evidence_ids"] = ToJsonArray(knownEvidenceIds),
                    ["has_draft_references"] = draftIds.Count > 0,
                    ["draft_submission_ids"] = ToJsonArray(draftIds),
                    ["submissions"] = submissionsArray,
                    ["by_schema"] = bySchemaObj
                };

                InjectCrossSubmissionAmbient(context, crossObj);

                var summary = submissionsArray.Count == 0
                    ? WorkflowMessages.NoSiblingSubmissionsFound(extractedId.Type, extractedId.Value)
                    : WorkflowMessages.LoadedSiblingSubmissions(submissionsArray.Count, extractedId.Type, extractedId.Value, draftIds.Count);

                return Result<EnrichmentEvalSummary>.Success(new EnrichmentEvalSummary(submissionsArray.Count, draftIds, summary));
            },
            eval => new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Succeeded,
                ItemCount: eval.SiblingCount,
                Summary: eval.Summary),
            err => new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Failed,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            runtimeAddress: stepContext.RuntimeAddress);

        if (stepResult.IsFailure)
        {
            return stepResult.Error;
        }

        return ApplyDraftPolicy(context, stepResult.Value);
    }

    private WorkflowStepOutcome ApplyDraftPolicy(
        WorkflowContext context,
        EnrichmentEvalSummary eval)
    {
        var issueCount = 0;
        var succeeded = true;

        if (context.TryGetItem<SubmissionFlowContextItem>(out var flowItem))
        {
            context.SetItem(flowItem with { DraftCount = eval.DraftIds.Count });
        }

        if (context.OperationKind is WorkflowOperationKind.SubmissionFinalise or WorkflowOperationKind.SubmissionStatus &&
            eval.DraftIds.Count > 0)
        {
            var pointer = context.Schema.Metadata.IdentifierConfig?.JsonPointer ?? context.Options.DefaultIdentifierPointerFallback;
            var draftList = string.Join(", ", eval.DraftIds);

            switch (context.Policy.CrossSubmissionDraftPolicy)
            {
                case CrossSubmissionDraftPolicy.BlockFinaliseOnDraftReferences:
                {
                    var msg = WorkflowMessages.BlockFinaliseOnDraftReferences(draftList);
                    var err = new ValidationError(
                        PropertyPath: pointer,
                        Message: msg,
                        RuleId: "CrossSubmission.DraftReferenceBlocked",
                        Severity: RuleSeverity.Error,
                        Action: "reject_submission",
                        EngineId: StepId);
                    context.AllIssues.Add(err);
                    issueCount++;
                    succeeded = !RuleSeverity.Error.IsAtOrAbove(context.Policy.FailOnMinimumSeverity);
                    break;
                }
                case CrossSubmissionDraftPolicy.WarnOnDraftReferences:
                {
                    var msg = WorkflowMessages.WarnOnDraftReferences(draftList);
                    var warn = new ValidationError(
                        PropertyPath: pointer,
                        Message: msg,
                        RuleId: "CrossSubmission.DraftReferenceWarning",
                        Severity: RuleSeverity.Warning,
                        Action: "highlight_issue",
                        EngineId: StepId);
                    context.AllIssues.Add(warn);
                    issueCount++;
                    succeeded = !RuleSeverity.Warning.IsAtOrAbove(context.Policy.FailOnMinimumSeverity);
                    break;
                }
                case CrossSubmissionDraftPolicy.AllowDraftReferences:
                    break;
            }
        }

        return new WorkflowStepOutcome(
            Succeeded: succeeded,
            Summary: eval.Summary,
            TraceOutcome: issueCount > 0 && !succeeded
                ? SubmissionProcessOutcome.ValidationErrorsFound
                : SubmissionProcessOutcome.Succeeded,
            ItemsEvaluated: eval.SiblingCount,
            ViolationCount: issueCount);
    }

    private static bool TryExtractFixtureCrossSubmission(
        IReadOnlyDictionary<string, JsonNode?>? fixtures,
        out JsonObject? crossObj)
    {
        crossObj = null;
        if (fixtures is null)
        {
            return false;
        }

        if (TryGetFixtureValueIgnoreCase(fixtures, "cross_submission", out var direct) && direct is JsonObject directObj)
        {
            crossObj = directObj.DeepClone().AsObject();
            return true;
        }

        if (TryGetFixtureValueIgnoreCase(fixtures, "ambient", out var ambientNode) &&
            ambientNode is JsonObject ambientObj &&
            TryGetPropertyIgnoreCase(ambientObj, "cross_submission", out var nested) &&
            nested is JsonObject nestedObj)
        {
            crossObj = nestedObj.DeepClone().AsObject();
            return true;
        }

        return false;
    }

    private static bool TryGetFixtureValueIgnoreCase(
        IReadOnlyDictionary<string, JsonNode?> fixtures,
        string targetKey,
        out JsonNode? value)
    {
        if (fixtures.TryGetValue(targetKey, out value))
        {
            return true;
        }

        foreach (var (key, node) in fixtures)
        {
            if (string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase))
            {
                value = node;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonObject obj, string name, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(name, out value))
        {
            return true;
        }

        foreach (var (key, node) in obj)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = node;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static void InjectCrossSubmissionAmbient(WorkflowContext context, JsonObject crossObj)
    {
        var ambientRoot = context.AmbientContext.TryGetValue("ambient", out var existingAmbient) && existingAmbient is JsonObject existingObj
            ? existingObj
            : new JsonObject();
        ambientRoot["cross_submission"] = crossObj;
        context.AmbientContext["ambient"] = ambientRoot;
        context.AmbientContext["cross_submission"] = crossObj;
    }

    private static void HarvestEstateEntities(
        JsonNode rootNode,
        JsonArray siblingSites,
        JsonArray siblingBlocks,
        HashSet<string> knownSiteIds,
        HashSet<string> knownBlockIds,
        HashSet<string> knownEvidenceIds)
    {
        var seenSiblingSites = new HashSet<string>(StringComparer.Ordinal);
        var seenSiblingBlocks = new HashSet<string>(StringComparer.Ordinal);

        if (rootNode["sites"] is JsonArray sites)
        {
            foreach (var site in sites)
            {
                if (TryGetStringProperty(site, "id", "siteId", "site_id", "name") is { } siteKey)
                {
                    knownSiteIds.Add(siteKey);
                    if (seenSiblingSites.Add(siteKey))
                    {
                        siblingSites.Add(siteKey);
                    }
                }

                if (site?["blocks"] is JsonArray nestedBlocks)
                {
                    HarvestBlocks(nestedBlocks, siblingBlocks, seenSiblingBlocks, knownBlockIds);
                }
            }
        }

        if (rootNode["blocks"] is JsonArray topBlocks)
        {
            HarvestBlocks(topBlocks, siblingBlocks, seenSiblingBlocks, knownBlockIds);
        }

        if (rootNode["evidence"] is JsonArray evidenceList)
        {
            foreach (var ev in evidenceList)
            {
                if (TryGetStringProperty(ev, "id", "evidenceId", "evidence_id") is { } evId)
                {
                    knownEvidenceIds.Add(evId);
                }
            }
        }
    }

    private static void HarvestBlocks(
        JsonArray blocks,
        JsonArray siblingBlocks,
        HashSet<string> seenSiblingBlocks,
        HashSet<string> knownBlockIds)
    {
        foreach (var block in blocks)
        {
            if (TryGetStringProperty(block, "id", "blockId", "block_id", "name") is { } blockKey)
            {
                knownBlockIds.Add(blockKey);
                if (seenSiblingBlocks.Add(blockKey))
                {
                    siblingBlocks.Add(blockKey);
                }
            }
        }
    }

    private static string? TryGetStringProperty(JsonNode? node, params string[] keys)
    {
        if (node is not JsonObject obj)
        {
            return null;
        }

        foreach (var key in keys)
        {
            if (obj.TryGetPropertyValue(key, out var valNode) &&
                valNode is JsonValue jv &&
                jv.TryGetValue<string>(out var val) &&
                !string.IsNullOrWhiteSpace(val))
            {
                return val;
            }
        }

        return null;
    }

    private static List<string> ExtractDraftIdsFromFixture(JsonObject crossObj)
    {
        var ids = new List<string>();
        if (crossObj.TryGetPropertyValue("draft_submission_ids", out var draftArrNode) && draftArrNode is JsonArray dArr)
        {
            foreach (var item in dArr)
            {
                if (item is JsonValue jv && jv.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                {
                    ids.Add(s);
                }
            }
        }

        if (ids.Count == 0 &&
            crossObj.TryGetPropertyValue("submissions", out var subsNode) &&
            subsNode is JsonArray subsArr)
        {
            foreach (var item in subsArr)
            {
                if (item is JsonObject obj &&
                    obj.TryGetPropertyValue("status", out var statusNode) &&
                    Enum.TryParse<SubmissionLifecycleState>(statusNode?.ToString(), ignoreCase: true, out var fixtureStatus) &&
                    fixtureStatus == SubmissionLifecycleState.Draft)
                {
                    var id = obj["submissionId"]?.ToString() ?? "fixture-draft";
                    ids.Add(id);
                }
            }
        }

        if (ids.Count == 0 &&
            crossObj.TryGetPropertyValue("has_draft_references", out var flagNode) &&
            flagNode is JsonValue jvFlag &&
            jvFlag.TryGetValue<bool>(out var hasDraft) &&
            hasDraft)
        {
            ids.Add("fixture-draft");
        }

        return ids;
    }

    private static int ExtractSubmissionCount(JsonObject crossObj)
    {
        return crossObj.TryGetPropertyValue("submissions", out var node) && node is JsonArray arr
            ? arr.Count
            : 1;
    }

    private static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var arr = new JsonArray();
        foreach (var v in values)
        {
            arr.Add(v);
        }
        return arr;
    }

    private sealed record EnrichmentEvalSummary(int SiblingCount, IReadOnlyList<string> DraftIds, string Summary);
}
