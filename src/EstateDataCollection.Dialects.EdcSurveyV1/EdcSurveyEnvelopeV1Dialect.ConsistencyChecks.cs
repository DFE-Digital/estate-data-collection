using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EstateDataCollection.Application.Abstraction.Dialects.Contexts;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Dialects.EdcSurveyV1.Models;

namespace EstateDataCollection.Dialects.EdcSurveyV1;

public sealed partial class EdcSurveyEnvelopeV1Dialect
{
    private const string DefaultEdcCodePattern = @"^[A-Za-z0-9_\-][A-Za-z0-9_.\-/&+ ]{0,63}$";

    public void AnalyseContract(ContractDialectAnalysisContext context)
    {
        var rawContract = context.Request.DialectAttachments.GetEdcContract();
        if (rawContract is null)
        {
            return;
        }

        var referenceData = context.Request.DialectAttachments.GetEdcReferenceData();
        var contract = rawContract.WithReferenceData(referenceData);

        CheckReferenceDataIntegrity(rawContract, referenceData, context.AddFinding);
        CheckCodePatterns(contract, context.AddFinding);
        CheckDanglingReferences(contract, context.AddFinding);
        CheckEmptyCatalogues(contract, context.Request.Rules, context.AddFinding);
        CheckMandatoryAndDuplicateRules(contract, context.AddFinding);
        CheckFormatRuleMismatches(contract, context.AddFinding);
        CheckMultiAnswerSingularRules(contract, context.AddFinding);
        CheckMissingExclusiveMetadata(contract, context.AddFinding);
        CheckQuestionCelRules(contract, context);
        CheckSchemaEnvelopeDrift(contract, context.Request.ExternalSchemaJson, context.AddFinding);
    }

    private static void CheckReferenceDataIntegrity(
        EdcCollectionContract rawContract,
        EdcReferenceData? referenceData,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        var externalLists = rawContract.RefDataLists
            .Where(l => string.Equals(l.ValuesIn, "referenceData", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (referenceData is null)
        {
            if (externalLists.Count > 0)
            {
                var names = string.Join(", ", externalLists.Select(l => l.Id));
                addFinding(
                    RuleSeverity.Error,
                    "/customProperties/referenceData",
                    $"Contract declares {externalLists.Count} external reference-data list(s) ({names}) with valuesIn: referenceData, but no companion .reference-data.yaml was supplied.",
                    "EDC-REFDATA-MISSING",
                    new Dictionary<string, object?>
                    {
                        ["check"] = "edc_reference_data_integrity",
                        ["missingLists"] = externalLists.Select(l => l.Id).ToArray()
                    });
            }

            return;
        }

        if (!string.IsNullOrWhiteSpace(rawContract.ReferenceData?.Sha256) &&
            !string.Equals(rawContract.ReferenceData.Sha256.Trim(), referenceData.RawSha256, StringComparison.OrdinalIgnoreCase))
        {
            addFinding(
                RuleSeverity.Error,
                "/customProperties/referenceData/sha256",
                $"Companion reference-data file SHA-256 '{referenceData.RawSha256}' does not match contract manifest sha256 '{rawContract.ReferenceData.Sha256}'.",
                "EDC-REFDATA-SHA256",
                new Dictionary<string, object?>
                {
                    ["check"] = "edc_reference_data_integrity",
                    ["expectedSha256"] = rawContract.ReferenceData.Sha256,
                    ["actualSha256"] = referenceData.RawSha256
                });
        }

        var providedListIds = referenceData.RefDataLists
            .Select(l => l.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var ext in externalLists)
        {
            if (!providedListIds.Contains(ext.Id))
            {
                addFinding(
                    RuleSeverity.Error,
                    $"/customProperties/refDataLists/{ext.Id}",
                    $"External reference-data list '{ext.Id}' (valuesIn: referenceData) is missing from the companion reference-data YAML.",
                    "EDC-REFDATA-LIST-MISSING",
                    new Dictionary<string, object?>
                    {
                        ["check"] = "edc_reference_data_integrity",
                        ["listId"] = ext.Id
                    });
            }
        }
    }

    private static void CheckCodePatterns(
        EdcCollectionContract contract,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        var pattern = string.IsNullOrWhiteSpace(contract.AnswerCodePattern)
            ? DefaultEdcCodePattern
            : contract.AnswerCodePattern;

        Regex regex;
        try
        {
            regex = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
        }
        catch (ArgumentException)
        {
            return;
        }

        foreach (var list in contract.RefDataLists)
        {
            foreach (var val in list.Values)
            {
                if (!val.Active || string.IsNullOrEmpty(val.Code))
                {
                    continue;
                }

                if (!regex.IsMatch(val.Code))
                {
                    addFinding(
                        RuleSeverity.Error,
                        $"/customProperties/refDataLists/{list.Id}/{val.Code}",
                        $"Active ref-data code '{val.Code}' ({val.Code.Length} chars) in list '{list.Id}' violates envelope code pattern '{pattern}' and will fail JSON Schema validation.",
                        "EDC-CODE-PATTERN",
                        new Dictionary<string, object?>
                        {
                            ["check"] = "edc_code_pattern_mismatch",
                            ["listId"] = list.Id,
                            ["code"] = val.Code,
                            ["codeLength"] = val.Code.Length,
                            ["pattern"] = pattern
                        });
                }
            }
        }
    }

    private static void CheckDanglingReferences(
        EdcCollectionContract contract,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        var knownLevels = contract.LocationLevels.Select(l => l.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var knownSections = contract.Sections.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var knownLists = contract.RefDataLists.Select(l => l.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var knownQuestions = contract.Questions.Select(q => q.QuestionId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var lvl in contract.LocationLevels)
        {
            foreach (var parentLvl in lvl.ParentLevels)
            {
                if (!knownLevels.Contains(parentLvl))
                {
                    addFinding(
                        RuleSeverity.Error,
                        $"/customProperties/locationLevels/{lvl.Code}/parentLevels",
                        $"Location level '{lvl.Code}' references unknown parent level '{parentLvl}'.",
                        "EDC-DANGLING-LEVEL",
                        new Dictionary<string, object?> { ["check"] = "edc_dangling_contract_ref", ["level"] = lvl.Code, ["missingRef"] = parentLvl });
                }
            }

            foreach (var typeList in lvl.TypeLists)
            {
                if (!knownLists.Contains(typeList))
                {
                    addFinding(
                        RuleSeverity.Error,
                        $"/customProperties/locationLevels/{lvl.Code}/typeLists",
                        $"Location level '{lvl.Code}' references unknown typeList '{typeList}'.",
                        "EDC-DANGLING-LIST",
                        new Dictionary<string, object?> { ["check"] = "edc_dangling_contract_ref", ["level"] = lvl.Code, ["missingRef"] = typeList });
                }
            }
        }

        foreach (var q in contract.Questions)
        {
            if (knownLevels.Count > 0 && !knownLevels.Contains(q.TargetLevel))
            {
                addFinding(
                    RuleSeverity.Error,
                    $"/customProperties/questions/{q.Id}/targetLevel",
                    $"Question placement '{q.Id}' ({q.QuestionId}) targets unknown location level '{q.TargetLevel}'.",
                    "EDC-DANGLING-LEVEL",
                    new Dictionary<string, object?> { ["check"] = "edc_dangling_contract_ref", ["placementId"] = q.Id, ["missingRef"] = q.TargetLevel });
            }

            if (knownSections.Count > 0 && !string.IsNullOrWhiteSpace(q.SectionId) && !knownSections.Contains(q.SectionId))
            {
                addFinding(
                    RuleSeverity.Error,
                    $"/customProperties/questions/{q.Id}/sectionId",
                    $"Question placement '{q.Id}' ({q.QuestionId}) belongs to unknown section '{q.SectionId}'.",
                    "EDC-DANGLING-SECTION",
                    new Dictionary<string, object?> { ["check"] = "edc_dangling_contract_ref", ["placementId"] = q.Id, ["missingRef"] = q.SectionId });
            }

            if ((string.Equals(q.AnswerType, "SINGLE_SELECT", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(q.AnswerType, "MULTI_SELECT", StringComparison.OrdinalIgnoreCase)) &&
                !string.IsNullOrWhiteSpace(q.AnswerListId) &&
                !q.AnswerListId.StartsWith('(') &&
                !knownLists.Contains(q.AnswerListId))
            {
                addFinding(
                    RuleSeverity.Error,
                    $"/customProperties/questions/{q.Id}/answerListId",
                    $"Question placement '{q.Id}' ({q.QuestionId}) references unknown answerListId '{q.AnswerListId}'.",
                    "EDC-DANGLING-LIST",
                    new Dictionary<string, object?> { ["check"] = "edc_dangling_contract_ref", ["placementId"] = q.Id, ["missingRef"] = q.AnswerListId });
            }

            var celExpressions = new List<(string ScopeId, string Cel)>();
            if (!string.IsNullOrWhiteSpace(q.ConditionCel))
            {
                celExpressions.Add(($"{q.Id}:conditionCel", q.ConditionCel));
            }

            foreach (var r in q.Validation)
            {
                if (r.Active && !string.IsNullOrWhiteSpace(r.Cel))
                {
                    celExpressions.Add((string.IsNullOrWhiteSpace(r.Id) ? q.Id : r.Id, r.Cel));
                }
            }

            foreach (var (scopeId, cel) in celExpressions)
            {
                foreach (Match qMatch in QuestionRefInCelRegex().Matches(cel))
                {
                    var qRef = qMatch.Groups["qid"].Value;
                    if (!knownQuestions.Contains(qRef))
                    {
                        addFinding(
                            RuleSeverity.Error,
                            $"/customProperties/questions/{q.Id}",
                            $"CEL expression for '{scopeId}' references unknown questionId '{qRef}'.",
                            scopeId,
                            new Dictionary<string, object?> { ["check"] = "edc_dangling_contract_ref", ["placementId"] = q.Id, ["missingRef"] = qRef });
                    }
                }

                foreach (Match listMatch in ListRefInCelRegex().Matches(cel))
                {
                    var listRef = listMatch.Groups["listId"].Value;
                    if (!knownLists.Contains(listRef))
                    {
                        addFinding(
                            RuleSeverity.Error,
                            $"/customProperties/questions/{q.Id}",
                            $"CEL expression for '{scopeId}' references unknown reference-data list '{listRef}'.",
                            scopeId,
                            new Dictionary<string, object?> { ["check"] = "edc_dangling_contract_ref", ["placementId"] = q.Id, ["missingRef"] = listRef });
                    }
                }
            }
        }
    }

    private static void CheckEmptyCatalogues(
        EdcCollectionContract contract,
        IReadOnlyList<BusinessRule>? structuralRules,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        var listById = BuildRefDataListLookup(contract.RefDataLists, addFinding);
        var hasStrictTagRule = structuralRules?.Any(r =>
            string.Equals(r.Id, "STR-ENTITY-TAGS", StringComparison.OrdinalIgnoreCase) &&
            r.Severity.IsAtOrAbove(RuleSeverity.Error)) ?? false;
        var hasStrictElementRule = structuralRules?.Any(r =>
            string.Equals(r.Id, "STR-ENTITY-ELEMENT", StringComparison.OrdinalIgnoreCase) &&
            r.Severity.IsAtOrAbove(RuleSeverity.Error)) ?? false;

        foreach (var lvl in contract.LocationLevels.Where(l => l.UsedByCollection))
        {
            foreach (var listId in lvl.TypeLists)
            {
                if (listById.TryGetValue(listId, out var list) &&
                    list.Values.Count == 0 &&
                    !string.Equals(list.ValuesIn, "referenceData", StringComparison.OrdinalIgnoreCase))
                {
                    var suffix = hasStrictTagRule
                        ? " while STR-ENTITY-TAGS is severity: error (will reject submissions with entities at this level)."
                        : ".";
                    addFinding(
                        RuleSeverity.Warning,
                        $"/customProperties/refDataLists/{listId}",
                        $"Active location level '{lvl.Code}' uses typeList '{listId}' which has 0 values{suffix}",
                        "EDC-EMPTY-CATALOGUE",
                        new Dictionary<string, object?>
                        {
                            ["check"] = "edc_empty_catalogue_conflict",
                            ["level"] = lvl.Code,
                            ["listId"] = listId
                        });
                }
            }

            if (lvl.ElementRequired && contract.ElementCatalogue.Count == 0)
            {
                var suffix = hasStrictElementRule
                    ? " while STR-ENTITY-ELEMENT is severity: error (will reject submissions containing entities at this level)."
                    : ".";
                addFinding(
                    RuleSeverity.Warning,
                    $"/customProperties/locationLevels/{lvl.Code}/elementRequired",
                    $"Active location level '{lvl.Code}' sets elementRequired: true, but elementCatalogue is empty{suffix}",
                    "EDC-EMPTY-ELEMENT-CATALOGUE",
                    new Dictionary<string, object?>
                    {
                        ["check"] = "edc_empty_catalogue_conflict",
                        ["level"] = lvl.Code
                    });
            }
        }

        var reportedEmptyQuestionLists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var q in contract.Questions)
        {
            if ((string.Equals(q.AnswerType, "SINGLE_SELECT", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(q.AnswerType, "MULTI_SELECT", StringComparison.OrdinalIgnoreCase)) &&
                !string.IsNullOrWhiteSpace(q.AnswerListId) &&
                !q.AnswerListId.StartsWith('(') &&
                listById.TryGetValue(q.AnswerListId, out var list) &&
                list.Values.Count == 0 &&
                !string.Equals(list.ValuesIn, "referenceData", StringComparison.OrdinalIgnoreCase) &&
                reportedEmptyQuestionLists.Add(list.Id))
            {
                addFinding(
                    RuleSeverity.Warning,
                    $"/customProperties/refDataLists/{list.Id}",
                    $"Select question '{q.Id}' ({q.QuestionId}) uses answerListId '{list.Id}' which has 0 values.",
                    "EDC-EMPTY-CATALOGUE",
                    new Dictionary<string, object?>
                    {
                        ["check"] = "edc_empty_catalogue_conflict",
                        ["listId"] = list.Id,
                        ["placementId"] = q.Id
                    });
            }
        }
    }

    private static void CheckMandatoryAndDuplicateRules(
        EdcCollectionContract contract,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        var assignmentPlacements = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var q in contract.Questions)
        {
            var isNonUnconditional = string.Equals(q.Mandatory, "N", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(q.Mandatory, "C", StringComparison.OrdinalIgnoreCase);

            foreach (var r in q.Validation)
            {
                if (!r.Active)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(r.Id))
                {
                    if (!assignmentPlacements.TryGetValue(r.Id, out var pList))
                    {
                        pList = [];
                        assignmentPlacements[r.Id] = pList;
                    }

                    pList.Add(q.Id);
                }

                var isUnconditionalMand = string.Equals(r.RuleId, "VR-MAND", StringComparison.OrdinalIgnoreCase) ||
                                          string.Equals(r.RuleType, "MANDATORY", StringComparison.OrdinalIgnoreCase);

                if (isNonUnconditional && isUnconditionalMand)
                {
                    addFinding(
                        RuleSeverity.Warning,
                        $"/customProperties/questions/{q.Id}/validation/{r.Id}",
                        $"Placement '{q.Id}' ({q.FieldRef ?? q.QuestionId}) is marked mandatory: '{q.Mandatory}' but carries unconditional mandatory rule '{r.Id}' ({r.RuleId}).",
                        r.Id,
                        new Dictionary<string, object?>
                        {
                            ["check"] = "edc_mandatory_rule_conflict",
                            ["placementId"] = q.Id,
                            ["questionId"] = q.QuestionId,
                            ["assignmentId"] = r.Id,
                            ["mandatory"] = q.Mandatory
                        });
                }
            }
        }

        foreach (var (assignmentId, placements) in assignmentPlacements)
        {
            if (placements.Count > 1)
            {
                addFinding(
                    RuleSeverity.Warning,
                    $"/customProperties/questions/{placements[0]}/validation/{assignmentId}",
                    $"Rule assignment '{assignmentId}' is duplicated across {placements.Count} sibling placements ({string.Join(", ", placements)}).",
                    assignmentId,
                    new Dictionary<string, object?>
                    {
                        ["check"] = "edc_mandatory_rule_conflict",
                        ["assignmentId"] = assignmentId,
                        ["placements"] = placements.ToArray()
                    });
            }
        }
    }

    private static void CheckFormatRuleMismatches(
        EdcCollectionContract contract,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        foreach (var q in contract.Questions)
        {
            if (!string.IsNullOrWhiteSpace(q.Format))
            {
                var maxMatch = FormatMaxCharsRegex().Match(q.Format);
                if (maxMatch.Success && int.TryParse(maxMatch.Groups["max"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var formatMax))
                {
                    foreach (var r in q.Validation.Where(v => v.Active && string.Equals(v.RuleId, "VR-MAXLEN", StringComparison.OrdinalIgnoreCase)))
                    {
                        int? ruleMax = null;
                        if (r.Parameters.TryGetValue("max", out var rawMax) &&
                            int.TryParse(rawMax, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedParam))
                        {
                            ruleMax = parsedParam;
                        }
                        else if (!string.IsNullOrWhiteSpace(r.Cel))
                        {
                            var celMatch = CelSizeLteRegex().Match(r.Cel);
                            if (celMatch.Success && int.TryParse(celMatch.Groups["max"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCel))
                            {
                                ruleMax = parsedCel;
                            }
                        }

                        if (ruleMax.HasValue && ruleMax.Value != formatMax)
                        {
                            addFinding(
                                RuleSeverity.Warning,
                                $"/customProperties/questions/{q.Id}/validation/{r.Id}",
                                $"Placement '{q.Id}' ({q.FieldRef ?? q.QuestionId}) declares format '{q.Format}' (max {formatMax}) but rule '{r.Id}' ({r.RuleId}) enforces max {ruleMax.Value}.",
                                r.Id,
                                new Dictionary<string, object?>
                                {
                                    ["check"] = "edc_format_rule_mismatch",
                                    ["placementId"] = q.Id,
                                    ["formatMax"] = formatMax,
                                    ["ruleMax"] = ruleMax.Value
                                });
                        }
                    }
                }
            }

            if (q.Min.HasValue || q.Max.HasValue)
            {
                foreach (var r in q.Validation.Where(v => v.Active && string.Equals(v.RuleId, "VR-RANGE-NUM", StringComparison.OrdinalIgnoreCase)))
                {
                    if (q.Min.HasValue &&
                        r.Parameters.TryGetValue("min", out var rawMin) &&
                        decimal.TryParse(rawMin, NumberStyles.Number, CultureInfo.InvariantCulture, out var ruleMin) &&
                        ruleMin != q.Min.Value)
                    {
                        addFinding(
                            RuleSeverity.Warning,
                            $"/customProperties/questions/{q.Id}/validation/{r.Id}",
                            $"Placement '{q.Id}' declares min {q.Min.Value} but rule '{r.Id}' enforces min {ruleMin}.",
                            r.Id,
                            new Dictionary<string, object?> { ["check"] = "edc_format_rule_mismatch", ["placementId"] = q.Id });
                    }

                    if (q.Max.HasValue &&
                        r.Parameters.TryGetValue("max", out var rawMax) &&
                        decimal.TryParse(rawMax, NumberStyles.Number, CultureInfo.InvariantCulture, out var ruleMax) &&
                        ruleMax != q.Max.Value)
                    {
                        addFinding(
                            RuleSeverity.Warning,
                            $"/customProperties/questions/{q.Id}/validation/{r.Id}",
                            $"Placement '{q.Id}' declares max {q.Max.Value} but rule '{r.Id}' enforces max {ruleMax}.",
                            r.Id,
                            new Dictionary<string, object?> { ["check"] = "edc_format_rule_mismatch", ["placementId"] = q.Id });
                    }
                }
            }
        }
    }

    private static void CheckMultiAnswerSingularRules(
        EdcCollectionContract contract,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        foreach (var q in contract.Questions.Where(q => q.AllowMultiple))
        {
            var singularCall = $"answer('{q.QuestionId}')";
            var pluralCall = $"answers('{q.QuestionId}')";

            foreach (var r in q.Validation.Where(v => v.Active && !string.IsNullOrWhiteSpace(v.Cel)))
            {
                if (!string.Equals(r.RuleType, "FORMAT", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(r.RuleType, "RANGE", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (r.Cel!.Contains(singularCall, StringComparison.Ordinal) &&
                    !r.Cel.Contains(pluralCall, StringComparison.Ordinal))
                {
                    addFinding(
                        RuleSeverity.Warning,
                        $"/customProperties/questions/{q.Id}/validation/{r.Id}",
                        $"Placement '{q.Id}' ({q.QuestionId}) has allowMultiple: true, but {r.RuleType} rule '{r.Id}' ({r.RuleId}) calls singular {singularCall} instead of {pluralCall}.all(...).",
                        r.Id,
                        new Dictionary<string, object?>
                        {
                            ["check"] = "edc_multianswer_singular_rule",
                            ["placementId"] = q.Id,
                            ["questionId"] = q.QuestionId,
                            ["assignmentId"] = r.Id
                        });
                }
            }
        }
    }

    private static void CheckMissingExclusiveMetadata(
        EdcCollectionContract contract,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        var listById = BuildRefDataListLookup(contract.RefDataLists, addFinding: null);
        var reportedLists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var q in contract.Questions)
        {
            if (string.IsNullOrWhiteSpace(q.AnswerListId) || q.AnswerListId.StartsWith('('))
            {
                continue;
            }

            var usesExclusiveSelected = q.Validation.Any(v =>
                v.Active &&
                !string.IsNullOrWhiteSpace(v.Cel) &&
                v.Cel.Contains("exclusiveSelected(", StringComparison.Ordinal));

            if (!usesExclusiveSelected)
            {
                continue;
            }

            if (listById.TryGetValue(q.AnswerListId, out var list) &&
                list.Values.Count > 0 &&
                list.Values.All(v => v.Exclusive is null) &&
                reportedLists.Add(list.Id))
            {
                addFinding(
                    RuleSeverity.Warning,
                    $"/customProperties/refDataLists/{list.Id}",
                    $"MULTI_SELECT list '{list.Id}' is evaluated with exclusiveSelected(...) (e.g. on {q.Id}), but none of its {list.Values.Count} values declare an explicit 'exclusive' boolean flag.",
                    "EDC-MISSING-EXCLUSIVE",
                    new Dictionary<string, object?>
                    {
                        ["check"] = "edc_missing_exclusive_metadata",
                        ["listId"] = list.Id,
                        ["placementId"] = q.Id
                    });
            }
        }
    }

    private static void CheckQuestionCelRules(
        EdcCollectionContract contract,
        ContractDialectAnalysisContext context)
    {
        context.EnginesByName.TryGetValue("cel", out var celEngine);

        foreach (var q in contract.Questions)
        {
            if (!string.IsNullOrWhiteSpace(q.ConditionCel))
            {
                ValidateCelExpression(
                    q.ConditionCel,
                    $"{q.Id}:conditionCel",
                    $"/customProperties/questions/{q.Id}/conditionCel",
                    celEngine,
                    context);
            }

            foreach (var r in q.Validation)
            {
                if (!r.Active)
                {
                    continue;
                }

                var ruleTag = string.IsNullOrWhiteSpace(r.Id) ? r.RuleId : r.Id;
                var path = $"/customProperties/questions/{q.Id}/validation/{ruleTag}";

                if (!string.IsNullOrWhiteSpace(r.CelIssue) || string.IsNullOrWhiteSpace(r.Cel))
                {
                    context.AddFinding(
                        RuleSeverity.Warning,
                        path,
                        string.IsNullOrWhiteSpace(r.CelIssue)
                            ? $"Active validation rule '{ruleTag}' on '{q.Id}' has no CEL expression."
                            : $"Active validation rule '{ruleTag}' on '{q.Id}' has an untranslated CEL issue: {r.CelIssue}",
                        ruleTag,
                        new Dictionary<string, object?>
                        {
                            ["check"] = "edc_untranslated_cel",
                            ["placementId"] = q.Id,
                            ["assignmentId"] = r.Id
                        });
                    continue;
                }

                ValidateCelExpression(r.Cel, ruleTag, path, celEngine, context);
            }
        }
    }

    private static void ValidateCelExpression(
        string celExpression,
        string ruleId,
        string propertyPath,
        IQualityRuleEngine? celEngine,
        ContractDialectAnalysisContext context)
    {
        context.ValidateCelFunctionCalls(celExpression, ruleId, propertyPath);

        if (celEngine is not null)
        {
            var syntheticRule = new BusinessRule
            {
                Id = ruleId,
                Engine = "cel",
                Path = propertyPath,
                Implementation = JsonValue.Create(celExpression)
            };

            var syntaxErrors = celEngine.ValidateSyntax(syntheticRule, ruleId);
            foreach (var err in syntaxErrors)
            {
                context.AddFinding(
                    RuleSeverity.Error,
                    propertyPath,
                    $"CEL compilation failed for '{ruleId}': {err.Message}",
                    ruleId,
                    new Dictionary<string, object?>
                    {
                        ["check"] = "edc_cel_compile",
                        ["expression"] = celExpression
                    });
            }
        }
    }

    private static void CheckSchemaEnvelopeDrift(
        EdcCollectionContract contract,
        string? externalSchemaJson,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        if (contract.HasNonStandardDateFormat)
        {
            addFinding(
                RuleSeverity.Warning,
                "/schema/submission/properties/answerSets/items/properties/answers/items/properties/valueDate",
                "ODCS schema declares a non-standard logicalTypeOptions.format (e.g. 'yyyy-MM-dd') on a logicalType: date property; standard JSON Schema format 'date' is emitted instead.",
                "EDC-ENVELOPE-DATE-FORMAT",
                new Dictionary<string, object?>
                {
                    ["check"] = "edc_schema_envelope_drift",
                    ["detail"] = "non_standard_date_format"
                });
        }

        if (!string.IsNullOrWhiteSpace(externalSchemaJson) &&
            !externalSchemaJson.Contains("\"oneOf\"", StringComparison.Ordinal))
        {
            addFinding(
                RuleSeverity.Warning,
                "/schema/submission",
                "External JSON Schema supplied alongside the EDC ODCS contract does not declare the answer value 'oneOf' constraint expected by the EDC envelope.",
                "EDC-ENVELOPE-SCHEMA-DRIFT",
                new Dictionary<string, object?>
                {
                    ["check"] = "edc_schema_envelope_drift",
                    ["detail"] = "missing_answer_oneof"
                });
        }
    }

    private static Dictionary<string, EdcRefDataList> BuildRefDataListLookup(
        IReadOnlyList<EdcRefDataList> lists,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?>? addFinding)
    {
        var map = new Dictionary<string, EdcRefDataList>(StringComparer.OrdinalIgnoreCase);
        foreach (var list in lists)
        {
            if (string.IsNullOrWhiteSpace(list.Id))
            {
                continue;
            }

            if (!map.TryAdd(list.Id, list))
            {
                addFinding?.Invoke(
                    RuleSeverity.Error,
                    $"/customProperties/refDataLists/{list.Id}",
                    $"Duplicate refDataLists entry '{list.Id}' declared in contract.",
                    "EDC-REFDATA-DUPLICATE-LIST",
                    new Dictionary<string, object?>
                    {
                        ["check"] = EdcAnalyserCheckKeys.ReferenceDataIntegrity,
                        ["listId"] = list.Id
                    });
            }
        }

        return map;
    }

    [GeneratedRegex(@"(?:answer|answers|refs|answeredCount|unit|countEvidence)\(\s*'(?<qid>Q-[A-Z0-9]+)'|answerAt\([^,]+,\s*'(?<qid>Q-[A-Z0-9]+)'", RegexOptions.CultureInvariant)]
    private static partial Regex QuestionRefInCelRegex();

    [GeneratedRegex(@"(?:active|listValue)\(\s*'(?<listId>[A-Z0-9_]+)'", RegexOptions.CultureInvariant)]
    private static partial Regex ListRefInCelRegex();

    [GeneratedRegex(@"(?i)\bmax(?:imum)?\s+(?<max>\d+)\s+char", RegexOptions.CultureInvariant)]
    private static partial Regex FormatMaxCharsRegex();

    [GeneratedRegex(@"<=\s*(?<max>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex CelSizeLteRegex();
}
