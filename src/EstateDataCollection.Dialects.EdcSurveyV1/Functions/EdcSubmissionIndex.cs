using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Functions.BuiltIn;
using EstateDataCollection.Dialects.EdcSurveyV1.Models;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Functions;

/// <summary>
/// Per-submission O(1) indexed view of an EDC v1.1.0 submission payload merged with its
/// <see cref="EdcCollectionContract"/> and companion <see cref="EdcReferenceData"/>.
/// Built once per submission validation pass by <see cref="EdcSubmissionIndexInitialiser"/>.
/// </summary>
public sealed class EdcSubmissionIndex
{
    public const string StateKey = "edc-envelope-v1";

    public static readonly string[] KnownAnswerValueFields =
    [
        "valueText",
        "valueInteger",
        "valueNumber",
        "valueDate",
        "valueBoolean",
        "valueCode",
        "valueCodes",
        "valueParts",
        "valueReference",
        "valueEvidenceIds"
    ];

    public static readonly HashSet<string> KnownAnswerValueFieldSet =
        new(KnownAnswerValueFields, StringComparer.Ordinal);

    public static readonly HashSet<string> DefaultExclusiveCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "NONE",
        "NO",
        "UNKNOWN",
        "N_A",
        "N/A",
        "NOT_APPLICABLE",
        "NONE_OF_THE_ABOVE"
    };

    public sealed record IndexedAnswer(
        string AnswerId,
        string EntityId,
        string SectionId,
        string QuestionId,
        string PlacementId,
        object? Value,
        bool IsUnknown,
        string? Unit,
        IReadOnlyList<string> ValueEvidenceIds);

    public sealed record IndexedEntity(
        string EntityId,
        string LevelCode,
        string? ParentEntityId,
        string BusinessKey,
        string? ReferenceCode,
        string? SubTypeCode,
        string? ElementCode,
        Dictionary<string, object?> ClrMap);

    public sealed record IndexedEvidence(
        string EvidenceId,
        string EvidenceTag,
        IReadOnlyList<(string TargetType, string TargetId, string? QuestionId)> Links);

    public EdcCollectionContract Contract { get; }
    public string? SubmissionId { get; }
    public string EffectiveSubmissionDate { get; }

    // Submission indices
    public IReadOnlyDictionary<string, IndexedEntity> EntitiesById { get; }
    public IReadOnlyDictionary<string, List<string>> ChildrenByParentId { get; }
    public IReadOnlyDictionary<string, string?> ParentByEntityId { get; }
    public IReadOnlyDictionary<string, IndexedEntity> GlobalEntityByRefOrKey { get; }
    public IReadOnlySet<string> AnswerSetIds { get; }
    public IReadOnlySet<string> AnswerIds { get; }
    public IReadOnlyDictionary<string, IndexedEvidence> EvidenceById { get; }
    public IReadOnlyDictionary<string, List<IndexedEvidence>> EvidenceByAnswerId { get; }
    public IReadOnlyDictionary<string, List<(IndexedEvidence Evidence, string? LinkQuestionId)>> EvidenceByEntityId { get; }
    public IReadOnlyDictionary<(string EntityId, string QuestionId), List<IndexedAnswer>> AnswersByEntityAndQuestion { get; }
    public IReadOnlyDictionary<string, List<IndexedAnswer>> AnswersByQuestionId { get; }

    // Contract indices (cached once per EdcCollectionContract across submissions)
    public IReadOnlyDictionary<string, Dictionary<string, object?>> LevelsByCode { get; }
    public IReadOnlyDictionary<string, EdcLocationLevel> LocationLevelModels { get; }
    public IReadOnlyDictionary<string, Dictionary<string, object?>> QuestionsByPlacementId { get; }
    public IReadOnlyDictionary<string, List<object?>> ActiveCodesByListId { get; }
    public IReadOnlyDictionary<(string ListId, string Code), Dictionary<string, object?>> ListValuesByListAndCode { get; }
    public IReadOnlySet<string> ExclusiveCodes { get; }
    public IReadOnlyDictionary<string, IReadOnlySet<string>> ExclusiveCodesByListId { get; }
    public IReadOnlyDictionary<string, string> AnswerListIdByQuestionId { get; }
    public List<object?> ElementCatalogueCodes { get; }

    private static readonly ConditionalWeakTable<EdcCollectionContract, EdcContractLookup> ContractLookupCache = new();
    private readonly Dictionary<string, Dictionary<string, IndexedEntity>> _subtreeCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _uniqueAcrossCache = new(StringComparer.Ordinal);

    private sealed class EdcContractLookup
    {
        public required IReadOnlyDictionary<string, Dictionary<string, object?>> LevelsByCode { get; init; }
        public required IReadOnlyDictionary<string, EdcLocationLevel> LocationLevelModels { get; init; }
        public required IReadOnlyDictionary<string, Dictionary<string, object?>> QuestionsByPlacementId { get; init; }
        public required IReadOnlyDictionary<string, List<object?>> ActiveCodesByListId { get; init; }
        public required IReadOnlyDictionary<(string ListId, string Code), Dictionary<string, object?>> ListValuesByListAndCode { get; init; }
        public required IReadOnlySet<string> ExclusiveCodes { get; init; }
        public required IReadOnlyDictionary<string, IReadOnlySet<string>> ExclusiveCodesByListId { get; init; }
        public required IReadOnlyDictionary<string, string> AnswerListIdByQuestionId { get; init; }
        public required List<object?> ElementCatalogueCodes { get; init; }

        public static EdcContractLookup Build(EdcCollectionContract contract)
        {
            var levelsByCode = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
            var levelModels = new Dictionary<string, EdcLocationLevel>(StringComparer.OrdinalIgnoreCase);
            foreach (var lvl in contract.LocationLevels)
            {
                levelModels[lvl.Code] = lvl;
                levelsByCode[lvl.Code] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["code"] = lvl.Code,
                    ["name"] = lvl.Name ?? lvl.Code,
                    ["hierarchyOrder"] = (long)lvl.HierarchyOrder,
                    ["parentLevels"] = lvl.ParentLevels.Cast<object?>().ToList(),
                    ["typeLists"] = lvl.TypeLists.Cast<object?>().ToList(),
                    ["mandatoryInHierarchy"] = lvl.MandatoryInHierarchy,
                    ["multiplePerParent"] = lvl.MultiplePerParent,
                    ["elementRequired"] = lvl.ElementRequired,
                    ["kind"] = lvl.Kind,
                    ["usedByCollection"] = lvl.UsedByCollection
                };
            }

            var questionsByPlacement = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
            var answerListIdByQuestion = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var q in contract.Questions)
            {
                if (!string.IsNullOrWhiteSpace(q.QuestionId) && !string.IsNullOrWhiteSpace(q.AnswerListId))
                {
                    answerListIdByQuestion.TryAdd(q.QuestionId, q.AnswerListId);
                }

                var qMap = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = q.Id,
                    ["questionId"] = q.QuestionId,
                    ["sectionId"] = q.SectionId,
                    ["answerType"] = q.AnswerType,
                    ["valueField"] = q.ValueField ?? string.Empty,
                    ["answerListId"] = q.AnswerListId ?? string.Empty,
                    ["targetLevel"] = q.TargetLevel,
                    ["allowUnknown"] = q.AllowUnknown,
                    ["allowMultiple"] = q.AllowMultiple
                };

                if (q.AppliesToType is { Codes.Count: > 0 })
                {
                    qMap["appliesToType"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["listId"] = q.AppliesToType.ListId ?? string.Empty,
                        ["codes"] = q.AppliesToType.Codes.Cast<object?>().ToList()
                    };
                }

                questionsByPlacement[q.Id] = qMap;
            }

            var activeCodesByList = new Dictionary<string, List<object?>>(StringComparer.Ordinal);
            var listValuesByPair = new Dictionary<(string, string), Dictionary<string, object?>>();
            var exclusiveByList = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
            var combinedExclusive = new HashSet<string>(DefaultExclusiveCodes, StringComparer.OrdinalIgnoreCase);

            foreach (var list in contract.RefDataLists)
            {
                var activeCodes = new List<object?>();
                HashSet<string>? listExplicitExclusive = null;
                foreach (var v in list.Values)
                {
                    if (v.Active)
                    {
                        activeCodes.Add(v.Code);
                    }

                    if (v.Exclusive == true)
                    {
                        listExplicitExclusive ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        listExplicitExclusive.Add(v.Code);
                        combinedExclusive.Add(v.Code);
                    }

                    listValuesByPair[(list.Id, v.Code)] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["code"] = v.Code,
                        ["label"] = v.Label ?? v.Code,
                        ["parentList"] = v.ParentList,
                        ["parentCode"] = v.ParentCode,
                        ["active"] = v.Active,
                        ["exclusive"] = v.Exclusive ?? false
                    };
                }

                activeCodesByList[list.Id] = activeCodes;
                if (listExplicitExclusive is { Count: > 0 })
                {
                    exclusiveByList[list.Id] = listExplicitExclusive;
                }
            }

            return new EdcContractLookup
            {
                LevelsByCode = levelsByCode,
                LocationLevelModels = levelModels,
                QuestionsByPlacementId = questionsByPlacement,
                ActiveCodesByListId = activeCodesByList,
                ListValuesByListAndCode = listValuesByPair,
                ExclusiveCodesByListId = exclusiveByList,
                ExclusiveCodes = combinedExclusive,
                AnswerListIdByQuestionId = answerListIdByQuestion,
                ElementCatalogueCodes = contract.ElementCatalogue.Select(e => (object?)e.Code).ToList()
            };
        }
    }

    public bool TryGetCachedUniqueAcross(string spec, out bool result) =>
        _uniqueAcrossCache.TryGetValue(spec, out result);

    public void CacheUniqueAcross(string spec, bool result) =>
        _uniqueAcrossCache[spec] = result;

    public EdcSubmissionIndex(
        JsonNode rootPayload,
        EdcCollectionContract contract,
        bool isLiveSubmission)
    {
        Contract = contract;

        var rootObj = rootPayload as JsonObject;
        SubmissionId = GetString(rootObj, "submissionId");
        EffectiveSubmissionDate = ResolveEffectiveSubmissionDate(rootObj, isLiveSubmission);

        // 1. Reuse cached static contract lookup tables per EdcCollectionContract instance
        var lookup = ContractLookupCache.GetValue(contract, static c => EdcContractLookup.Build(c));
        LevelsByCode = lookup.LevelsByCode;
        LocationLevelModels = lookup.LocationLevelModels;
        QuestionsByPlacementId = lookup.QuestionsByPlacementId;
        AnswerListIdByQuestionId = lookup.AnswerListIdByQuestionId;
        ActiveCodesByListId = lookup.ActiveCodesByListId;
        ListValuesByListAndCode = lookup.ListValuesByListAndCode;
        ExclusiveCodesByListId = lookup.ExclusiveCodesByListId;
        ExclusiveCodes = lookup.ExclusiveCodes;
        ElementCatalogueCodes = lookup.ElementCatalogueCodes;

        // 2. Index submission entities
        var entitiesById = new Dictionary<string, IndexedEntity>(StringComparer.Ordinal);
        var childrenByParent = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var parentByEntity = new Dictionary<string, string?>(StringComparer.Ordinal);
        var globalByRefOrKey = new Dictionary<string, IndexedEntity>(StringComparer.Ordinal);

        if (rootObj?["entities"] is JsonArray entitiesArr)
        {
            foreach (var entObj in entitiesArr.OfType<JsonObject>())
            {
                var entityId = GetString(entObj, "entityId");
                if (string.IsNullOrWhiteSpace(entityId))
                {
                    continue;
                }

                var levelCode = GetString(entObj, "levelCode") ?? string.Empty;
                var parentId = GetString(entObj, "parentEntityId");
                var businessKey = GetString(entObj, "businessKey") ?? string.Empty;
                var refCode = entObj["reference"] is JsonObject refObj ? GetString(refObj, "code") : null;
                var subTypeCode = entObj["subType"] is JsonObject subObj ? GetString(subObj, "code") : null;
                var elementCode = GetString(entObj, "elementCode");
                var clrMap = JsonNodeClrConverter.ToClr(entObj) as Dictionary<string, object?>
                             ?? new Dictionary<string, object?>(StringComparer.Ordinal);

                var indexed = new IndexedEntity(
                    entityId,
                    levelCode,
                    parentId,
                    businessKey,
                    refCode,
                    subTypeCode,
                    elementCode,
                    clrMap);

                if (!entitiesById.TryAdd(entityId, indexed))
                {
                    continue;
                }

                parentByEntity[entityId] = parentId;

                if (!string.IsNullOrWhiteSpace(parentId))
                {
                    if (!childrenByParent.TryGetValue(parentId, out var kids))
                    {
                        kids = [];
                        childrenByParent[parentId] = kids;
                    }

                    kids.Add(entityId);
                }

                if (!string.IsNullOrWhiteSpace(refCode))
                {
                    globalByRefOrKey.TryAdd(refCode, indexed);
                }

                if (!string.IsNullOrWhiteSpace(businessKey))
                {
                    globalByRefOrKey.TryAdd(businessKey, indexed);
                }
            }
        }

        EntitiesById = entitiesById;
        ChildrenByParentId = childrenByParent;
        ParentByEntityId = parentByEntity;
        GlobalEntityByRefOrKey = globalByRefOrKey;

        // 3. Index answerSets & answers
        var answerSetIds = new HashSet<string>(StringComparer.Ordinal);
        var answerIds = new HashSet<string>(StringComparer.Ordinal);
        var answersByEntityQ = new Dictionary<(string, string), List<IndexedAnswer>>();
        var answersByQ = new Dictionary<string, List<IndexedAnswer>>(StringComparer.Ordinal);

        if (rootObj?["answerSets"] is JsonArray answerSetsArr)
        {
            foreach (var setObj in answerSetsArr.OfType<JsonObject>())
            {
                var setId = GetString(setObj, "answerSetId");
                if (!string.IsNullOrWhiteSpace(setId))
                {
                    answerSetIds.Add(setId);
                }

                var entityId = GetString(setObj, "entityId") ?? string.Empty;
                var sectionId = GetString(setObj, "sectionId") ?? string.Empty;

                if (setObj["answers"] is not JsonArray answersArr)
                {
                    continue;
                }

                foreach (var ansObj in answersArr.OfType<JsonObject>())
                {
                    var ansId = GetString(ansObj, "answerId") ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(ansId))
                    {
                        answerIds.Add(ansId);
                    }

                    var questionId = GetString(ansObj, "questionId") ?? string.Empty;
                    var placementId = GetString(ansObj, "placementId") ?? string.Empty;
                    var isUnknown = ansObj["isUnknown"] is JsonValue uv && uv.TryGetValue<bool>(out var ub) && ub;
                    var unit = GetString(ansObj, "unit");

                    var valueEvidenceIds = new List<string>();
                    if (ansObj["valueEvidenceIds"] is JsonArray evIdsArr)
                    {
                        foreach (var evIdNode in evIdsArr)
                        {
                            if (evIdNode is JsonValue evVal && evVal.TryGetValue<string>(out var evId) && !string.IsNullOrWhiteSpace(evId))
                            {
                                valueEvidenceIds.Add(evId);
                            }
                        }
                    }

                    var value = isUnknown ? null : ExtractAnswerValue(ansObj);

                    var indexedAns = new IndexedAnswer(
                        ansId,
                        entityId,
                        sectionId,
                        questionId,
                        placementId,
                        value,
                        isUnknown,
                        unit,
                        valueEvidenceIds);

                    if (!string.IsNullOrWhiteSpace(entityId) && !string.IsNullOrWhiteSpace(questionId))
                    {
                        var key = (entityId, questionId);
                        if (!answersByEntityQ.TryGetValue(key, out var list))
                        {
                            list = [];
                            answersByEntityQ[key] = list;
                        }

                        list.Add(indexedAns);
                    }

                    if (!string.IsNullOrWhiteSpace(questionId))
                    {
                        if (!answersByQ.TryGetValue(questionId, out var qList))
                        {
                            qList = [];
                            answersByQ[questionId] = qList;
                        }

                        qList.Add(indexedAns);
                    }
                }
            }
        }

        AnswerSetIds = answerSetIds;
        AnswerIds = answerIds;
        AnswersByEntityAndQuestion = answersByEntityQ;
        AnswersByQuestionId = answersByQ;

        // 4. Index evidence manifest (including O(1) reverse link indices by answerId and entityId)
        var evidenceById = new Dictionary<string, IndexedEvidence>(StringComparer.Ordinal);
        var evidenceByAnswerId = new Dictionary<string, List<IndexedEvidence>>(StringComparer.Ordinal);
        var evidenceByEntityId = new Dictionary<string, List<(IndexedEvidence Evidence, string? LinkQuestionId)>>(StringComparer.Ordinal);
        if (rootObj?["evidence"] is JsonArray evidenceArr)
        {
            foreach (var evObj in evidenceArr.OfType<JsonObject>())
            {
                var evId = GetString(evObj, "evidenceId");
                if (string.IsNullOrWhiteSpace(evId))
                {
                    continue;
                }

                var tag = GetString(evObj, "evidenceTag") ?? string.Empty;
                var links = new List<(string, string, string?)>();
                if (evObj["links"] is JsonArray linksArr)
                {
                    foreach (var linkObj in linksArr.OfType<JsonObject>())
                    {
                        var targetType = GetString(linkObj, "targetType") ?? string.Empty;
                        var targetId = GetString(linkObj, "targetId") ?? string.Empty;
                        var qId = GetString(linkObj, "questionId");
                        if (!string.IsNullOrWhiteSpace(targetType) && !string.IsNullOrWhiteSpace(targetId))
                        {
                            links.Add((targetType, targetId, qId));
                        }
                    }
                }

                var indexedEv = new IndexedEvidence(evId, tag, links);
                if (evidenceById.TryAdd(evId, indexedEv))
                {
                    foreach (var (targetType, targetId, linkQId) in links)
                    {
                        if (string.Equals(targetType, "answer", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!evidenceByAnswerId.TryGetValue(targetId, out var answerEvList))
                            {
                                answerEvList = [];
                                evidenceByAnswerId[targetId] = answerEvList;
                            }

                            answerEvList.Add(indexedEv);
                        }
                        else if (string.Equals(targetType, "entity", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!evidenceByEntityId.TryGetValue(targetId, out var entityEvList))
                            {
                                entityEvList = [];
                                evidenceByEntityId[targetId] = entityEvList;
                            }

                            entityEvList.Add((indexedEv, linkQId));
                        }
                    }
                }
            }
        }

        EvidenceById = evidenceById;
        EvidenceByAnswerId = evidenceByAnswerId;
        EvidenceByEntityId = evidenceByEntityId;
    }

    public bool IsRecordLevel(string entityId)
    {
        if (!EntitiesById.TryGetValue(entityId, out var entity))
        {
            return false;
        }

        return LocationLevelModels.TryGetValue(entity.LevelCode, out var level) &&
               string.Equals(level.Kind, "record", StringComparison.OrdinalIgnoreCase);
    }

    public bool HasDirectAnswer(string entityId, string questionId)
    {
        if (!AnswersByEntityAndQuestion.TryGetValue((entityId, questionId), out var list) || list.Count == 0)
        {
            return false;
        }

        return list.Any(a => a.IsUnknown || IsNonBlank(a.Value));
    }

    public object? GetAnswerWithAncestorFallback(string? startEntityId, string questionId)
    {
        if (string.IsNullOrWhiteSpace(startEntityId))
        {
            return null;
        }

        // Fast-path depth 0: avoid allocating HashSet when the direct entity has the answer or has no parent.
        if (AnswersByEntityAndQuestion.TryGetValue((startEntityId, questionId), out var directList) && directList.Count > 0)
        {
            foreach (var ans in directList)
            {
                if (ans.Value is not null)
                {
                    return ans.Value;
                }
            }

            return null;
        }

        if (!ParentByEntityId.TryGetValue(startEntityId, out var cursor) || string.IsNullOrWhiteSpace(cursor))
        {
            return null;
        }

        var visited = new HashSet<string>(StringComparer.Ordinal) { startEntityId };

        while (!string.IsNullOrWhiteSpace(cursor) && visited.Add(cursor))
        {
            if (AnswersByEntityAndQuestion.TryGetValue((cursor, questionId), out var list) && list.Count > 0)
            {
                foreach (var ans in list)
                {
                    if (ans.Value is not null)
                    {
                        return ans.Value;
                    }
                }

                return null;
            }

            ParentByEntityId.TryGetValue(cursor, out cursor);
        }

        return null;
    }

    public object? GetDirectAnswer(string entityId, string questionId)
    {
        if (!AnswersByEntityAndQuestion.TryGetValue((entityId, questionId), out var list) || list.Count == 0)
        {
            return null;
        }

        foreach (var ans in list)
        {
            if (ans.Value is not null)
            {
                return ans.Value;
            }
        }

        return null;
    }

    public List<object?> GetDirectAnswers(string? entityId, string questionId)
    {
        if (string.IsNullOrWhiteSpace(entityId) ||
            !AnswersByEntityAndQuestion.TryGetValue((entityId, questionId), out var list) ||
            list.Count == 0)
        {
            return [];
        }

        var result = new List<object?>(list.Count);
        foreach (var ans in list)
        {
            if (ans.Value is not null)
            {
                result.Add(ans.Value);
            }
        }

        return result;
    }

    public IndexedEntity? FindEntityByRefInScope(string? currentEntityId, string locRef)
    {
        if (string.IsNullOrWhiteSpace(locRef))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(currentEntityId) || IsRecordLevel(currentEntityId))
        {
            return GlobalEntityByRefOrKey.TryGetValue(locRef, out var globalMatch) ? globalMatch : null;
        }

        var subtree = GetOrBuildSubtreeIndex(currentEntityId);
        return subtree.TryGetValue(locRef, out var subtreeMatch) ? subtreeMatch : null;
    }

    private Dictionary<string, IndexedEntity> GetOrBuildSubtreeIndex(string rootEntityId)
    {
        if (_subtreeCache.TryGetValue(rootEntityId, out var cached))
        {
            return cached;
        }

        var map = new Dictionary<string, IndexedEntity>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        stack.Push(rootEntityId);

        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!visited.Add(id))
            {
                continue;
            }

            if (EntitiesById.TryGetValue(id, out var ent))
            {
                if (!string.IsNullOrWhiteSpace(ent.ReferenceCode))
                {
                    map.TryAdd(ent.ReferenceCode, ent);
                }

                if (!string.IsNullOrWhiteSpace(ent.BusinessKey))
                {
                    map.TryAdd(ent.BusinessKey, ent);
                }
            }

            if (ChildrenByParentId.TryGetValue(id, out var kids))
            {
                foreach (var kid in kids)
                {
                    stack.Push(kid);
                }
            }
        }

        _subtreeCache[rootEntityId] = map;
        return map;
    }

    public static bool IsNonBlank(object? value)
    {
        return value switch
        {
            null => false,
            string s => !string.IsNullOrWhiteSpace(s),
            ICollection<object?> list => list.Count > 0,
            System.Collections.ICollection col => col.Count > 0,
            IDictionary<string, object?> map => map.Count > 0,
            _ => true
        };
    }

    private static object? ExtractAnswerValue(JsonObject ansObj)
    {
        foreach (var field in KnownAnswerValueFields)
        {
            if (ansObj.TryGetPropertyValue(field, out var valNode) && valNode is not null)
            {
                return JsonNodeClrConverter.ToClr(valNode);
            }
        }

        return null;
    }

    private static string ResolveEffectiveSubmissionDate(JsonObject? rootObj, bool isLiveSubmission)
    {
        // On live submissions, use the authoritative server UTC date so SOs cannot backdate submittedAt
        // to bypass yearsAgo(5) / <= submissionDate() checks.
        if (isLiveSubmission)
        {
            return DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        var submittedAt = GetString(rootObj, "submittedAt");
        if (TryExtractIsoDate(submittedAt, out var subDate))
        {
            return subDate;
        }

        var createdAt = GetString(rootObj, "createdAt");
        if (TryExtractIsoDate(createdAt, out var createdDate))
        {
            return createdDate;
        }

        return DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static bool TryExtractIsoDate(string? timestamp, out string dateStr)
    {
        dateStr = string.Empty;
        if (string.IsNullOrWhiteSpace(timestamp))
        {
            return false;
        }

        var trimmed = timestamp.Trim();
        if (trimmed.Length >= 10 &&
            DateOnly.TryParseExact(trimmed[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            dateStr = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return true;
        }

        if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            dateStr = DateOnly.FromDateTime(dto.UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return true;
        }

        return false;
    }

    private static string? GetString(JsonObject? obj, string propertyName)
    {
        if (obj is null || !obj.TryGetPropertyValue(propertyName, out var node) || node is not JsonValue jv)
        {
            return null;
        }

        return jv.TryGetValue<string>(out var s) ? s : jv.ToString();
    }
}

/// <summary>
/// Per-submission <see cref="IRuleFunctionContextInitializer"/> that builds <see cref="EdcSubmissionIndex"/>
/// and populates <c>submission</c> / <c>contract</c> root bindings ONCE when <c>context.EdcContract</c> is present.
/// Adds 0 ms overhead to non-EDC schemas.
/// </summary>
public sealed class EdcSubmissionIndexInitialiser : IRuleFunctionContextInitializer
{
    private static readonly ConditionalWeakTable<JsonObject, object> ContractClrCache = new();
    private static readonly ConditionalWeakTable<EdcCollectionContract, ConditionalWeakTable<EdcReferenceData, EdcCollectionContract>> MergedContractCache = new();

    public void Initialize(RuleFunctionExecutionContext context)
    {
        var contract = context.DialectAttachments.GetEdcContract();
        if (contract is null)
        {
            return;
        }

        var referenceData = context.DialectAttachments.GetEdcReferenceData();
        EdcCollectionContract mergedContract;
        if (referenceData is not null)
        {
            var perContract = MergedContractCache.GetOrCreateValue(contract);
            if (!perContract.TryGetValue(referenceData, out var cachedMerged))
            {
                cachedMerged = contract.WithReferenceData(referenceData);
                perContract.AddOrUpdate(referenceData, cachedMerged);
            }

            mergedContract = cachedMerged;
        }
        else
        {
            mergedContract = contract;
        }

        var index = new EdcSubmissionIndex(
            context.RootPayload,
            mergedContract,
            context.IsLiveSubmission);

        context.State[EdcSubmissionIndex.StateKey] = index;
        context.EffectiveSubmissionDate = index.EffectiveSubmissionDate;
        context.UseCleanTargetBindings = true;
        context.RootAliasBindingKeys.Add("submission");
        context.SharedCachedBindingKeys.Add("contract");

        context.CachedRootClr ??= JsonNodeClrConverter.ToClr(context.RootPayload);
        context.ExtraBindings["submission"] = context.CachedRootClr;
        context.ExtraBindings["contract"] = ContractClrCache.GetValue(
            mergedContract.RawContractMap,
            static rawMap => JsonNodeClrConverter.ToClr(rawMap) ?? new Dictionary<string, object?>(StringComparer.Ordinal));
    }
}
