using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Dialects.EdcSurveyV1.Models;

namespace EstateDataCollection.Dialects.EdcSurveyV1.Parsing;

/// <summary>
/// Extracts strongly-typed <see cref="EdcCollectionContract"/> and <see cref="EdcReferenceData"/> models
/// from parsed ODCS v3.2.0 YAML JSON ASTs while stripping platform-control keys from the CEL <c>contract</c> map
/// and hydrating safe defaults for strict CEL evaluation.
/// </summary>
internal static class EdcContractExtractor
{
    private static readonly HashSet<string> PlatformControlCustomPropertyKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "failOnMinimumSeverity",
        "validation.failOnMinimumSeverity",
        "crossSubmissionDraftPolicy",
        "validation.crossSubmissionDraftPolicy",
        "numericToleranceOverride",
        "validation.numericToleranceOverride",
        "workflow",
        "workflow.steps",
        "validation.workflow",
        "validation.workflow.steps",
        "workflowSteps",
        "filePolicy",
        "files",
        "files.policy",
        "attachments.policy",
        "draftMergeStrategy",
        "validation.draftMergeStrategy",
        "keyedArrayMergeRules",
        "serverEnvelope",
        "validation.serverEnvelope",
        "dialectOptions",
        "validation.dialectOptions"
    };

    public static bool IsEdcEnvelopeContract(IReadOnlyDictionary<string, JsonNode?> topCustomProps)
    {
        if (topCustomProps.TryGetValue("envelope", out var envNode) &&
            envNode is JsonObject envObj &&
            !string.IsNullOrWhiteSpace(GetString(envObj, "schemaId")))
        {
            return true;
        }

        return topCustomProps.ContainsKey("questions") && topCustomProps.ContainsKey("locationLevels");
    }

    public static EdcCollectionContract? TryExtract(
        JsonObject contractObj,
        JsonObject selectedSchemaObj,
        IReadOnlyDictionary<string, JsonNode?> topCustomProps,
        bool hasNonStandardDateFormat)
    {
        if (!IsEdcEnvelopeContract(topCustomProps))
        {
            return null;
        }

        var contractId = GetString(contractObj, "id") ?? string.Empty;
        var contractName = GetString(contractObj, "name");
        var contractVersion = GetString(contractObj, "version");

        var sourceWorkbook = ParseSourceWorkbook(topCustomProps.GetValueOrDefault("sourceWorkbook") as JsonObject);
        var collection = ParseCollectionInfo(topCustomProps.GetValueOrDefault("collection") as JsonObject, contractId, contractName);
        var envelope = ParseEnvelopeInfo(topCustomProps.GetValueOrDefault("envelope") as JsonObject);
        var ruleEngine = ParseRuleEngineInfo(topCustomProps.GetValueOrDefault("ruleEngine") as JsonObject);
        var referenceData = ParseReferenceDataManifest(topCustomProps.GetValueOrDefault("referenceData") as JsonObject);
        var rootLevel = GetScalarString(topCustomProps.GetValueOrDefault("rootLevel")) ?? "ESTABLISHMENT";
        var locationLevels = ParseLocationLevels(topCustomProps.GetValueOrDefault("locationLevels") as JsonArray);
        var evidenceTags = ParseStringArray(topCustomProps.GetValueOrDefault("evidenceTags") as JsonArray);
        var sections = ParseSections(topCustomProps.GetValueOrDefault("sections") as JsonArray);
        var questions = ParseQuestions(topCustomProps.GetValueOrDefault("questions") as JsonArray);
        var refDataLists = ParseRefDataLists(topCustomProps.GetValueOrDefault("refDataLists") as JsonArray);
        var preSurvey = ParsePreSurveyInfo(topCustomProps.GetValueOrDefault("preSurvey") as JsonObject);

        var declaredProps = ExtractDeclaredTopLevelProperties(selectedSchemaObj);
        var answerCodePattern = ExtractAnswerCodePattern(selectedSchemaObj);
        var rawContractMap = BuildSanitisedContractMap(topCustomProps);

        return new EdcCollectionContract
        {
            ContractId = contractId,
            ContractName = contractName,
            ContractVersion = contractVersion,
            SourceWorkbook = sourceWorkbook,
            Collection = collection,
            Envelope = envelope,
            RuleEngine = ruleEngine,
            ReferenceData = referenceData,
            RootLevel = rootLevel,
            LocationLevels = locationLevels,
            EvidenceTags = evidenceTags,
            Sections = sections,
            Questions = questions,
            RefDataLists = refDataLists,
            PreSurvey = preSurvey,
            DeclaredEnvelopeProperties = declaredProps,
            AnswerCodePattern = answerCodePattern,
            HasNonStandardDateFormat = hasNonStandardDateFormat,
            RawContractMap = rawContractMap
        };
    }

    public static Result<EdcReferenceData> ExtractReferenceData(JsonObject docObj, string rawYaml)
    {
        var kind = GetString(docObj, "kind") ?? "EdcReferenceData";
        var contractId = GetString(docObj, "contractId");
        var contractVersion = GetString(docObj, "contractVersion");
        var collectionId = GetString(docObj, "collectionId");
        var rawSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawYaml))).ToLowerInvariant();

        var elements = new List<EdcElementCatalogueEntry>();
        if (docObj["elementCatalogue"] is JsonObject catObj && catObj["elements"] is JsonArray elemsArr)
        {
            foreach (var elemObj in elemsArr.OfType<JsonObject>())
            {
                var code = GetString(elemObj, "code");
                if (string.IsNullOrWhiteSpace(code))
                {
                    continue;
                }

                elements.Add(new EdcElementCatalogueEntry(
                    Code: code,
                    Name: GetString(elemObj, "name"),
                    Scheme: GetString(elemObj, "scheme"),
                    Parent: GetString(elemObj, "parent"),
                    InScope: GetBool(elemObj, "inScope") ?? true,
                    RawNode: elemObj.DeepClone().AsObject()));
            }
        }

        var refDataLists = ParseRefDataLists(docObj["refDataLists"] as JsonArray);

        return new EdcReferenceData(
            Kind: kind,
            ContractId: contractId,
            ContractVersion: contractVersion,
            CollectionId: collectionId,
            RawSha256: rawSha256,
            ElementCatalogueElements: elements,
            RefDataLists: refDataLists);
    }

    private static JsonObject BuildSanitisedContractMap(IReadOnlyDictionary<string, JsonNode?> topCustomProps)
    {
        var map = new JsonObject();
        foreach (var (key, value) in topCustomProps)
        {
            if (PlatformControlCustomPropertyKeys.Contains(key))
            {
                continue;
            }

            map[key] = value?.DeepClone();
        }

        // Hydrate safe defaults on locationLevels so strict CEL rules (e.g. STR-ENTITY-TAGS / STR-ENTITY-REF-LIST)
        // never throw no_such_key when build_contract.py's clean() omits empty lists/booleans.
        if (map["locationLevels"] is JsonArray levelsArr)
        {
            foreach (var lvl in levelsArr.OfType<JsonObject>())
            {
                if (!lvl.ContainsKey("parentLevels") || lvl["parentLevels"] is null)
                {
                    lvl["parentLevels"] = new JsonArray();
                }

                if (!lvl.ContainsKey("typeLists") || lvl["typeLists"] is null)
                {
                    lvl["typeLists"] = new JsonArray();
                }

                if (!lvl.ContainsKey("elementRequired") || lvl["elementRequired"] is null)
                {
                    lvl["elementRequired"] = false;
                }

                if (!lvl.ContainsKey("kind") || lvl["kind"] is null)
                {
                    lvl["kind"] = "physical";
                }
            }
        }

        // Hydrate safe defaults on refDataLists[].values[] (parentList / parentCode / active)
        if (map["refDataLists"] is JsonArray listsArr)
        {
            foreach (var listObj in listsArr.OfType<JsonObject>())
            {
                if (listObj["values"] is not JsonArray valsArr)
                {
                    continue;
                }

                foreach (var valObj in valsArr.OfType<JsonObject>())
                {
                    if (!valObj.ContainsKey("parentList") || valObj["parentList"] is null)
                    {
                        valObj["parentList"] = string.Empty;
                    }

                    if (!valObj.ContainsKey("parentCode") || valObj["parentCode"] is null)
                    {
                        valObj["parentCode"] = string.Empty;
                    }

                    if (!valObj.ContainsKey("active") || valObj["active"] is null)
                    {
                        valObj["active"] = true;
                    }
                }
            }
        }

        return map;
    }

    private static HashSet<string> ExtractDeclaredTopLevelProperties(JsonObject selectedSchemaObj)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (selectedSchemaObj["properties"] is JsonArray propsArr)
        {
            foreach (var prop in propsArr.OfType<JsonObject>())
            {
                var name = GetString(prop, "name");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }

    private static string? ExtractAnswerCodePattern(JsonObject selectedSchemaObj)
    {
        if (selectedSchemaObj["properties"] is not JsonArray topProps)
        {
            return null;
        }

        var answerSetsProp = topProps.OfType<JsonObject>()
            .FirstOrDefault(p => string.Equals(GetString(p, "name"), "answerSets", StringComparison.Ordinal));
        if (answerSetsProp?["items"] is JsonObject asItem && asItem["properties"] is JsonArray asProps)
        {
            var answersProp = asProps.OfType<JsonObject>()
                .FirstOrDefault(p => string.Equals(GetString(p, "name"), "answers", StringComparison.Ordinal));
            if (answersProp?["items"] is JsonObject ansItem && ansItem["properties"] is JsonArray ansProps)
            {
                var valueCodeProp = ansProps.OfType<JsonObject>()
                    .FirstOrDefault(p => string.Equals(GetString(p, "name"), "valueCode", StringComparison.Ordinal));
                if (valueCodeProp?["logicalTypeOptions"] is JsonObject opts &&
                    GetString(opts, "pattern") is { Length: > 0 } pat)
                {
                    return pat;
                }
            }
        }

        var entitiesProp = topProps.OfType<JsonObject>()
            .FirstOrDefault(p => string.Equals(GetString(p, "name"), "entities", StringComparison.Ordinal));
        if (entitiesProp?["items"] is JsonObject entItem && entItem["properties"] is JsonArray entProps)
        {
            var refProp = entProps.OfType<JsonObject>()
                .FirstOrDefault(p => string.Equals(GetString(p, "name"), "reference", StringComparison.Ordinal));
            if (refProp?["properties"] is JsonArray refProps)
            {
                var codeProp = refProps.OfType<JsonObject>()
                    .FirstOrDefault(p => string.Equals(GetString(p, "name"), "code", StringComparison.Ordinal));
                if (codeProp?["logicalTypeOptions"] is JsonObject opts &&
                    GetString(opts, "pattern") is { Length: > 0 } pat)
                {
                    return pat;
                }
            }
        }

        return null;
    }

    private static EdcSourceWorkbook? ParseSourceWorkbook(JsonObject? obj)
    {
        if (obj is null)
        {
            return null;
        }

        return new EdcSourceWorkbook(
            File: GetString(obj, "file"),
            Version: GetString(obj, "version"),
            Sha256: GetString(obj, "sha256"));
    }

    private static EdcCollectionInfo ParseCollectionInfo(JsonObject? obj, string fallbackId, string? fallbackName)
    {
        if (obj is null)
        {
            return new EdcCollectionInfo(fallbackId, fallbackName, null, null, null, []);
        }

        var categories = obj["dataCategories"] is JsonArray catArr
            ? ParseStringArray(catArr)
            : GetString(obj, "dataCategories") is { Length: > 0 } single
                ? [single]
                : [];

        return new EdcCollectionInfo(
            Id: GetString(obj, "id") ?? fallbackId,
            Name: GetString(obj, "name") ?? fallbackName,
            ProformaVersion: GetString(obj, "proformaVersion"),
            Status: GetString(obj, "status"),
            Frequency: GetString(obj, "frequency"),
            DataCategories: categories);
    }

    private static EdcEnvelopeInfo ParseEnvelopeInfo(JsonObject? obj)
    {
        var valueFields = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (obj?["answerValueField"] is JsonObject avfObj)
        {
            foreach (var (k, v) in avfObj)
            {
                valueFields[k] = v is null ? null : GetScalarString(v);
            }
        }

        return new EdcEnvelopeInfo(
            SchemaId: GetString(obj, "schemaId") ?? string.Empty,
            SchemaVersion: GetString(obj, "schemaVersion") ?? "1.1.0",
            AnswerValueField: valueFields,
            RuleEngine: GetString(obj, "ruleEngine") ?? "cel");
    }

    private static EdcRuleEngineInfo? ParseRuleEngineInfo(JsonObject? obj)
    {
        if (obj is null)
        {
            return null;
        }

        return new EdcRuleEngineInfo(
            Engine: GetString(obj, "engine") ?? "cel",
            Language: GetString(obj, "language"),
            Semantics: GetString(obj, "semantics"),
            Variables: ParseStringMap(obj["variables"] as JsonObject),
            Functions: ParseStringMap(obj["functions"] as JsonObject));
    }

    private static EdcReferenceDataManifest? ParseReferenceDataManifest(JsonObject? obj)
    {
        if (obj is null)
        {
            return null;
        }

        var file = GetString(obj, "file");
        if (string.IsNullOrWhiteSpace(file))
        {
            return null;
        }

        return new EdcReferenceDataManifest(
            File: file,
            Sha256: GetString(obj, "sha256"),
            Contains: ParseStringArray(obj["contains"] as JsonArray));
    }

    private static IReadOnlyList<EdcLocationLevel> ParseLocationLevels(JsonArray? arr)
    {
        if (arr is null || arr.Count == 0)
        {
            return [];
        }

        var levels = new List<EdcLocationLevel>(arr.Count);
        foreach (var obj in arr.OfType<JsonObject>())
        {
            var code = GetString(obj, "code");
            if (string.IsNullOrWhiteSpace(code))
            {
                continue;
            }

            levels.Add(new EdcLocationLevel(
                Code: code,
                Name: GetString(obj, "name"),
                HierarchyOrder: GetInt(obj, "hierarchyOrder") ?? 0,
                ParentLevels: ParseStringArray(obj["parentLevels"] as JsonArray),
                TypeLists: ParseStringArray(obj["typeLists"] as JsonArray),
                MandatoryInHierarchy: GetBool(obj, "mandatoryInHierarchy") ?? false,
                MultiplePerParent: GetBool(obj, "multiplePerParent") ?? false,
                ElementRequired: GetBool(obj, "elementRequired") ?? false,
                Kind: GetString(obj, "kind") ?? "physical",
                UsedByCollection: GetBool(obj, "usedByCollection") ?? true));
        }

        return levels;
    }

    private static IReadOnlyList<EdcSection> ParseSections(JsonArray? arr)
    {
        if (arr is null || arr.Count == 0)
        {
            return [];
        }

        var sections = new List<EdcSection>(arr.Count);
        foreach (var obj in arr.OfType<JsonObject>())
        {
            var id = GetString(obj, "id");
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            sections.Add(new EdcSection(
                Id: id,
                DataCategory: GetString(obj, "dataCategory"),
                Name: GetString(obj, "name"),
                DefaultTargetLevel: GetString(obj, "defaultTargetLevel"),
                TargetLevels: ParseStringArray(obj["targetLevels"] as JsonArray),
                DisplayOrder: GetInt(obj, "displayOrder") ?? 0));
        }

        return sections;
    }

    private static IReadOnlyList<EdcQuestionPlacement> ParseQuestions(JsonArray? arr)
    {
        if (arr is null || arr.Count == 0)
        {
            return [];
        }

        var questions = new List<EdcQuestionPlacement>(arr.Count);
        foreach (var obj in arr.OfType<JsonObject>())
        {
            var id = GetString(obj, "id");
            var questionId = GetString(obj, "questionId");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(questionId))
            {
                continue;
            }

            EdcAppliesToType? appliesToType = null;
            if (obj["appliesToType"] is JsonObject attObj)
            {
                appliesToType = new EdcAppliesToType(
                    ListId: GetString(attObj, "listId"),
                    Codes: ParseStringArray(attObj["codes"] as JsonArray));
            }

            EdcQuestionEvidenceSpec? evidence = null;
            if (obj["evidence"] is JsonObject evObj)
            {
                evidence = new EdcQuestionEvidenceSpec(
                    Required: GetString(evObj, "required"),
                    Type: GetString(evObj, "type"),
                    Tag: GetString(evObj, "tag"));
            }

            var validationRules = ParseQuestionValidationRules(obj["validation"] as JsonArray);

            questions.Add(new EdcQuestionPlacement(
                Id: id,
                QuestionId: questionId,
                SectionId: GetString(obj, "sectionId") ?? string.Empty,
                DisplayOrder: GetInt(obj, "displayOrder") ?? 0,
                FieldRef: GetString(obj, "fieldRef"),
                DataItemName: GetString(obj, "dataItemName"),
                Text: GetString(obj, "text"),
                AnswerType: GetString(obj, "answerType") ?? "TEXT",
                ValueField: GetString(obj, "valueField"),
                AnswerListId: GetString(obj, "answerListId"),
                Unit: GetString(obj, "unit"),
                Format: GetString(obj, "format"),
                Min: GetDecimal(obj, "min"),
                Max: GetDecimal(obj, "max"),
                AllowUnknown: GetBool(obj, "allowUnknown") ?? false,
                AllowMultiple: GetBool(obj, "allowMultiple") ?? false,
                TargetLevel: GetString(obj, "targetLevel") ?? "ESTABLISHMENT",
                AppliesToType: appliesToType,
                Mandatory: GetString(obj, "mandatory"),
                Condition: GetString(obj, "condition"),
                ConditionCel: GetString(obj, "conditionCel"),
                DataSource: GetString(obj, "dataSource"),
                Stage: GetString(obj, "stage"),
                Evidence: evidence,
                Validation: validationRules));
        }

        return questions;
    }

    private static IReadOnlyList<EdcQuestionValidationRule> ParseQuestionValidationRules(JsonArray? arr)
    {
        if (arr is null || arr.Count == 0)
        {
            return [];
        }

        var rules = new List<EdcQuestionValidationRule>(arr.Count);
        foreach (var obj in arr.OfType<JsonObject>())
        {
            var id = GetString(obj, "id") ?? string.Empty;
            var ruleId = GetString(obj, "ruleId") ?? id;
            rules.Add(new EdcQuestionValidationRule(
                Id: id,
                RuleId: ruleId,
                Name: GetString(obj, "name"),
                RuleType: GetString(obj, "ruleType") ?? string.Empty,
                Trigger: GetString(obj, "trigger") ?? "ON_SUBMIT",
                Severity: GetString(obj, "severity") ?? "ERROR",
                Cel: GetString(obj, "cel"),
                CelIssue: GetString(obj, "celIssue"),
                SourceExpression: GetString(obj, "sourceExpression"),
                Message: GetString(obj, "message") ?? GetString(obj, "name") ?? ruleId,
                AppliesInSection: GetString(obj, "appliesInSection"),
                OverrideAllowed: GetBool(obj, "overrideAllowed") ?? false,
                Active: GetBool(obj, "active") ?? true,
                Parameters: ParseStringMap(obj["parameters"] as JsonObject)));
        }

        return rules;
    }

    private static IReadOnlyList<EdcRefDataList> ParseRefDataLists(JsonArray? arr)
    {
        if (arr is null || arr.Count == 0)
        {
            return [];
        }

        var lists = new List<EdcRefDataList>(arr.Count);
        foreach (var obj in arr.OfType<JsonObject>())
        {
            var id = GetString(obj, "id");
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            var values = new List<EdcRefDataValue>();
            if (obj["values"] is JsonArray valsArr)
            {
                foreach (var valObj in valsArr.OfType<JsonObject>())
                {
                    var code = GetString(valObj, "code");
                    if (string.IsNullOrWhiteSpace(code))
                    {
                        continue;
                    }

                    values.Add(new EdcRefDataValue(
                        Code: code,
                        Label: GetString(valObj, "label"),
                        Definition: GetString(valObj, "definition"),
                        SortOrder: GetInt(valObj, "sortOrder"),
                        ParentList: GetString(valObj, "parentList") ?? string.Empty,
                        ParentCode: GetString(valObj, "parentCode") ?? string.Empty,
                        Active: GetBool(valObj, "active") ?? true,
                        Exclusive: GetBool(valObj, "exclusive")));
                }
            }

            lists.Add(new EdcRefDataList(
                Id: id,
                Name: GetString(obj, "name"),
                Category: GetString(obj, "category"),
                ValuesIn: GetString(obj, "valuesIn"),
                ValueCount: GetInt(obj, "valueCount") ?? values.Count,
                Values: values));
        }

        return lists;
    }

    private static EdcPreSurveyInfo? ParsePreSurveyInfo(JsonObject? obj)
    {
        if (obj is null)
        {
            return null;
        }

        var excluded = new List<EdcPreSurveyExcludedRule>();
        if (obj["excludedRuleAssignments"] is JsonArray exArr)
        {
            foreach (var item in exArr.OfType<JsonObject>())
            {
                excluded.Add(new EdcPreSurveyExcludedRule(
                    AssignmentId: GetString(item, "assignmentId") ?? string.Empty,
                    QuestionId: GetString(item, "questionId") ?? string.Empty,
                    RuleId: GetString(item, "ruleId") ?? string.Empty,
                    Reason: GetString(item, "reason")));
            }
        }

        return new EdcPreSurveyInfo(
            Selection: GetString(obj, "selection"),
            Questions: GetInt(obj, "questions") ?? 0,
            DistinctQuestionIds: GetInt(obj, "distinctQuestionIds") ?? 0,
            ExcludedRuleAssignments: excluded);
    }

    private static IReadOnlyList<string> ParseStringArray(JsonArray? arr)
    {
        if (arr is null || arr.Count == 0)
        {
            return [];
        }

        var result = new List<string>(arr.Count);
        foreach (var item in arr)
        {
            var s = GetScalarString(item);
            if (!string.IsNullOrWhiteSpace(s))
            {
                result.Add(s);
            }
        }

        return result;
    }

    private static IReadOnlyDictionary<string, string> ParseStringMap(JsonObject? obj)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (obj is null)
        {
            return map;
        }

        foreach (var (k, v) in obj)
        {
            var s = GetScalarString(v);
            if (s is not null)
            {
                map[k] = s;
            }
        }

        return map;
    }

    private static string? GetString(JsonObject? obj, string propertyName)
    {
        if (obj is null || !obj.TryGetPropertyValue(propertyName, out var node))
        {
            return null;
        }

        return GetScalarString(node);
    }

    private static string? GetScalarString(JsonNode? node)
    {
        if (node is not JsonValue val)
        {
            return null;
        }

        if (val.TryGetValue<string>(out var s))
        {
            return s;
        }

        return val.ToString();
    }

    private static int? GetInt(JsonObject obj, string propertyName)
    {
        if (!obj.TryGetPropertyValue(propertyName, out var node) || node is not JsonValue val)
        {
            return null;
        }

        if (val.TryGetValue<int>(out var i))
        {
            return i;
        }

        if (val.TryGetValue<long>(out var l) && l is >= int.MinValue and <= int.MaxValue)
        {
            return (int)l;
        }

        if (val.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static decimal? GetDecimal(JsonObject obj, string propertyName)
    {
        if (!obj.TryGetPropertyValue(propertyName, out var node) || node is not JsonValue val)
        {
            return null;
        }

        if (val.TryGetValue<decimal>(out var dec))
        {
            return dec;
        }

        if (val.TryGetValue<double>(out var dbl) &&
            !double.IsNaN(dbl) &&
            !double.IsInfinity(dbl) &&
            dbl >= (double)decimal.MinValue &&
            dbl <= (double)decimal.MaxValue)
        {
            try
            {
                return (decimal)dbl;
            }
            catch (OverflowException)
            {
                return null;
            }
        }

        if (val.TryGetValue<long>(out var l))
        {
            return l;
        }

        if (val.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static bool? GetBool(JsonObject obj, string propertyName)
    {
        if (!obj.TryGetPropertyValue(propertyName, out var node) || node is not JsonValue val)
        {
            return null;
        }

        if (val.TryGetValue<bool>(out var b))
        {
            return b;
        }

        if (val.TryGetValue<string>(out var s) && bool.TryParse(s, out var parsed))
        {
            return parsed;
        }

        return null;
    }
}
