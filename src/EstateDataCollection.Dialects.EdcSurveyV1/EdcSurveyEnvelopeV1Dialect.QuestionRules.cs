using System.Diagnostics;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects.Contexts;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Dialects.EdcSurveyV1.Functions;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Dialects.EdcSurveyV1;

public sealed partial class EdcSurveyEnvelopeV1Dialect
{
    private static readonly HashSet<string> BlankSkippedRuleTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "LIST_MEMBERSHIP",
        "FORMAT",
        "RANGE",
        "CROSS_FIELD",
        "REFERENTIAL",
        "UNIQUENESS"
    };

    public bool TryDowngradeRuleViolation(
        BusinessRule rule,
        JsonNode contextNode,
        RuleFunctionExecutionContext functionContext,
        SchemaValidationPolicy? validationPolicy,
        out RuleSeverity downgradedSeverity)
    {
        downgradedSeverity = rule.Severity;
        if (!validationPolicy.IsAllowEmptyCatalogueTagWarningsEnabled() ||
            !functionContext.TryGetState<EdcSubmissionIndex>(EdcSubmissionIndex.StateKey, out var index) ||
            index is null)
        {
            return false;
        }

        if (string.Equals(rule.Id, "STR-ENTITY-ELEMENT", StringComparison.OrdinalIgnoreCase))
        {
            if (index.ElementCatalogueCodes.Count == 0)
            {
                downgradedSeverity = RuleSeverity.Warning;
                return true;
            }

            return false;
        }

        if (string.Equals(rule.Id, "STR-ENTITY-TAGS", StringComparison.OrdinalIgnoreCase) &&
            contextNode is JsonObject entityObj &&
            entityObj["levelCode"] is JsonValue lcVal &&
            lcVal.TryGetValue<string>(out var levelCode) &&
            index.LocationLevelModels.TryGetValue(levelCode, out var level) &&
            level.TypeLists.Count > 1)
        {
            var hasEmptyTypeList = level.TypeLists.Any(listId =>
                !index.ActiveCodesByListId.TryGetValue(listId, out var codes) || codes.Count == 0);
            if (!hasEmptyTypeList || entityObj["tags"] is not JsonArray tagsArr)
            {
                return false;
            }

            foreach (var listId in level.TypeLists)
            {
                var matchingCount = tagsArr
                    .OfType<JsonObject>()
                    .Count(t => t["listId"] is JsonValue lv &&
                                lv.TryGetValue<string>(out var lid) &&
                                string.Equals(lid, listId, StringComparison.Ordinal));
                if (matchingCount != 1)
                {
                    return false;
                }
            }

            downgradedSeverity = RuleSeverity.Warning;
            return true;
        }

        return false;
    }

    public void EvaluateAdditionalRules(ContractDialectRuleEvaluationContext context)
    {
        var contract = context.ValidationOptions.DialectAttachments.GetEdcContract();
        if (contract is not { Questions.Count: > 0 })
        {
            return;
        }

        var engine = context.ResolveEngine(contract.Envelope.RuleEngine);
        if (engine is null)
        {
            return;
        }

        if (!context.FunctionContext.TryGetState<EdcSubmissionIndex>(EdcSubmissionIndex.StateKey, out var index) || index is null)
        {
            return;
        }

        var isDraftOnly = context.ValidationOptions.OperationKind == WorkflowOperationKind.SubmissionDraft;
        var evaluatedEntityAssignments = new HashSet<(string EntityId, string AssignmentId)>();

        var entitiesByLevel = new Dictionary<string, List<EdcSubmissionIndex.IndexedEntity>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in index.EntitiesById.Values)
        {
            if (!entitiesByLevel.TryGetValue(entity.LevelCode, out var bucket))
            {
                bucket = [];
                entitiesByLevel[entity.LevelCode] = bucket;
            }

            bucket.Add(entity);
        }

        var entityJsonById = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        if (context.RootNode is JsonObject rootObj && rootObj["entities"] is JsonArray entArr)
        {
            foreach (var entObj in entArr.OfType<JsonObject>())
            {
                if (entObj["entityId"] is JsonValue jv && jv.TryGetValue<string>(out var eid) && !string.IsNullOrWhiteSpace(eid))
                {
                    entityJsonById.TryAdd(eid, entObj);
                }
            }
        }

        var evaluatedCount = 0;
        var violationCount = 0;
        long elapsedTicks = 0;
        var hasFailure = false;
        string? lastError = null;

        foreach (var placement in contract.Questions)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            if (placement.Validation.Count == 0 ||
                !entitiesByLevel.TryGetValue(placement.TargetLevel, out var levelEntities) ||
                levelEntities.Count == 0)
            {
                continue;
            }

            // Pre-build O(1) subtype set and reusable BusinessRule instances once per placement instead of per entity.
            HashSet<string>? appliesToCodeSet = placement.AppliesToType is { Codes.Count: > 0 } attSpec
                ? new HashSet<string>(attSpec.Codes, StringComparer.OrdinalIgnoreCase)
                : null;

            BusinessRule? condRule = !string.IsNullOrWhiteSpace(placement.ConditionCel)
                ? new BusinessRule
                {
                    Id = $"{placement.Id}.conditionCel",
                    Type = "custom",
                    Engine = contract.Envelope.RuleEngine,
                    Description = $"Placement condition for {placement.Id}",
                    Severity = RuleSeverity.Error,
                    Path = placement.Id,
                    Implementation = JsonValue.Create(placement.ConditionCel)
                }
                : null;

            var preparedRules = new List<(Models.EdcQuestionValidationRule Rule, BusinessRule SyntheticRule, string RuleId, RuleSeverity Severity, bool SkipWhenBlank)>(placement.Validation.Count);
            foreach (var rule in placement.Validation)
            {
                if (!rule.Active || string.IsNullOrWhiteSpace(rule.Cel) || !IsTriggerActive(rule.Trigger, isDraftOnly))
                {
                    continue;
                }

                var severity = RuleSeverityExtensions.ParseOrDefault(rule.Severity, RuleSeverity.Error);
                var ruleId = !string.IsNullOrWhiteSpace(rule.RuleId) ? rule.RuleId : rule.Id;
                var syntheticRule = new BusinessRule
                {
                    Id = ruleId,
                    Type = "custom",
                    Engine = contract.Envelope.RuleEngine,
                    Description = rule.Message,
                    Severity = severity,
                    Path = placement.Id,
                    Implementation = JsonValue.Create(rule.Cel)
                };

                preparedRules.Add((rule, syntheticRule, ruleId, severity, BlankSkippedRuleTypes.Contains(rule.RuleType)));
            }

            if (preparedRules.Count == 0)
            {
                continue;
            }

            var fieldLabel = !string.IsNullOrWhiteSpace(placement.FieldRef) ? placement.FieldRef : placement.QuestionId;

            foreach (var entity in levelEntities)
            {
                if (appliesToCodeSet is not null &&
                    (string.IsNullOrWhiteSpace(entity.SubTypeCode) || !appliesToCodeSet.Contains(entity.SubTypeCode)))
                {
                    continue;
                }

                var hasDirectAnswer = index.HasDirectAnswer(entity.EntityId, placement.QuestionId);
                var entityNode = entityJsonById.TryGetValue(entity.EntityId, out var rawEntObj) ? (JsonNode)rawEntObj : context.RootNode;

                context.FunctionContext.CurrentEntityId = entity.EntityId;
                context.FunctionContext.CurrentQuestionId = placement.QuestionId;
                context.FunctionContext.CurrentTargetNode = entityNode;
                context.FunctionContext.CurrentEnclosingParent = null;

                // Evaluate placement-level conditionCel gate when present (skip placement rules when condition is false).
                if (condRule is not null)
                {
                    var condOutcome = engine.Evaluate(condRule, entityNode, context.RootNode);
                    if (condOutcome.IsSuccess && !condOutcome.Value)
                    {
                        continue;
                    }
                }

                foreach (var (rule, syntheticRule, ruleId, severity, skipWhenBlank) in preparedRules)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();

                    if (!string.IsNullOrWhiteSpace(rule.Id) &&
                        !evaluatedEntityAssignments.Add((entity.EntityId, rule.Id)))
                    {
                        continue;
                    }

                    if (!hasDirectAnswer && skipWhenBlank)
                    {
                        continue;
                    }

                    evaluatedCount++;
                    var evalStart = Stopwatch.GetTimestamp();
                    var evalOutcome = engine.Evaluate(syntheticRule, entityNode, context.RootNode);
                    elapsedTicks += Stopwatch.GetTimestamp() - evalStart;

                    if (evalOutcome.IsFailure)
                    {
                        var propertyPath = $"/entities/{entity.EntityId}/{fieldLabel}";
                        var errMsg = evalOutcome.Error.Description ?? WorkflowMessages.RuleEvaluationFailedFallback(ruleId);
                        context.Violations.Add(new ValidationError(
                            PropertyPath: propertyPath,
                            Message: errMsg,
                            RuleId: ruleId,
                            Severity: severity,
                            Action: syntheticRule.EffectiveAction,
                            EngineId: engine.EngineName));
                        violationCount++;
                        hasFailure = true;
                        lastError ??= errMsg;
                        continue;
                    }

                    if (!evalOutcome.Value)
                    {
                        var propertyPath = $"/entities/{entity.EntityId}/{fieldLabel}";
                        var diagnosticMessage = !string.IsNullOrWhiteSpace(rule.Id)
                            ? $"[{rule.Id}/{placement.Id}] {rule.Message}"
                            : rule.Message;
                        context.RecordRuleViolation(ruleId, engine.EngineName, severity.ToKeyString(), propertyPath, diagnosticMessage);
                        context.Violations.Add(new ValidationError(
                            PropertyPath: propertyPath,
                            Message: diagnosticMessage,
                            RuleId: ruleId,
                            Severity: severity,
                            Action: syntheticRule.EffectiveAction,
                            EngineId: engine.EngineName));
                        violationCount++;
                    }
                }
            }
        }

        context.FunctionContext.CurrentEntityId = null;
        context.FunctionContext.CurrentQuestionId = null;
        context.FunctionContext.CurrentTargetNode = null;
        context.FunctionContext.CurrentEnclosingParent = null;

        if (evaluatedCount > 0)
        {
            context.RecordEngineMetrics(engine.Descriptor, evaluatedCount, violationCount, elapsedTicks, hasFailure, lastError);
        }
    }

    private static bool IsTriggerActive(string? trigger, bool isDraftOnly)
    {
        if (string.IsNullOrWhiteSpace(trigger))
        {
            return !isDraftOnly;
        }

        if (string.Equals(trigger, "POST_COLLECTION", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (isDraftOnly)
        {
            return string.Equals(trigger, "ON_ENTRY", StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(trigger, "ON_ENTRY", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trigger, "ON_SUBMIT", StringComparison.OrdinalIgnoreCase);
    }
}
