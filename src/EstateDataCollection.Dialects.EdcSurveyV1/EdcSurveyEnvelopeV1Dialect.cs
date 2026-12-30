using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Dialects.Contexts;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Dialects.EdcSurveyV1.Parsing;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Dialects.EdcSurveyV1;

/// <summary>
/// Self-contained <see cref="IContractDialect"/> plugin for DfE's shared EDC Survey Envelope v1.1.0
/// (<c>urn:dfe:edc:submission-schema:1.*</c>, used by Non-CCD, Pre-Survey, and future CCD-Core collections).
/// Inherits <see cref="ContractDialectBase"/> and opts into all five dialect capabilities:
/// <see cref="IDialectSchemaParser"/>, <see cref="IDialectPolicyProvider"/>,
/// <see cref="IDialectContractAnalyser"/>, <see cref="IDialectRuleEvaluator"/>, and
/// <see cref="IDialectEntityExtractor"/> (ADR 0035).
/// </summary>
public sealed partial class EdcSurveyEnvelopeV1Dialect :
    ContractDialectBase,
    IDialectSchemaParser,
    IDialectPolicyProvider,
    IDialectContractAnalyser,
    IDialectRuleEvaluator,
    IDialectEntityExtractor
{
    public const string Id = "edc-survey-envelope-v1";

    private static readonly ContractDialectCelScopeInfo EdcCelScopeInfo = new(
        RootPayloadAliases: new HashSet<string>(StringComparer.Ordinal) { "submission" },
        EnclosingParentAliases: new HashSet<string>(StringComparer.Ordinal) { "parent" },
        ExternalMetadataRoots: new HashSet<string>(StringComparer.Ordinal) { "contract" });

    private static readonly IReadOnlyDictionary<string, AnalyserCheckSeverity> EdcDefaultCheckSeverities =
        new Dictionary<string, AnalyserCheckSeverity>(StringComparer.OrdinalIgnoreCase)
        {
            [EdcAnalyserCheckKeys.CodePatternMismatch] = AnalyserCheckSeverity.Error,
            [EdcAnalyserCheckKeys.CelCompile] = AnalyserCheckSeverity.Error,
            [EdcAnalyserCheckKeys.UntranslatedCel] = AnalyserCheckSeverity.Warning,
            [EdcAnalyserCheckKeys.DanglingContractRef] = AnalyserCheckSeverity.Error,
            [EdcAnalyserCheckKeys.EmptyCatalogueConflict] = AnalyserCheckSeverity.Warning,
            [EdcAnalyserCheckKeys.MandatoryRuleConflict] = AnalyserCheckSeverity.Warning,
            [EdcAnalyserCheckKeys.FormatRuleMismatch] = AnalyserCheckSeverity.Warning,
            [EdcAnalyserCheckKeys.MultiAnswerSingularRule] = AnalyserCheckSeverity.Warning,
            [EdcAnalyserCheckKeys.MissingExclusiveMetadata] = AnalyserCheckSeverity.Warning,
            [EdcAnalyserCheckKeys.ReferenceDataIntegrity] = AnalyserCheckSeverity.Error,
            [EdcAnalyserCheckKeys.SchemaEnvelopeDrift] = AnalyserCheckSeverity.Warning
        };

    public static IReadOnlyList<KeyedArrayMergeRule> DefaultKeyedArrayMergeRules { get; } =
    [
        new KeyedArrayMergeRule("/entities", ["entityId"]),
        new KeyedArrayMergeRule("/answerSets", ["entityId", "sectionId"], FallbackKeyFields: ["answerSetId"]),
        new KeyedArrayMergeRule("/answerSets/*/answers", ["answerId"]),
        new KeyedArrayMergeRule("/evidence", ["evidenceId"])
    ];

    public static ServerEnvelopePolicy DefaultServerEnvelopePolicy { get; } = new()
    {
        OnlyStampSchemaDeclaredProperties = true,
        ForbiddenClientPaths = ["/validationResults"],
        FieldBindings =
        [
            new ServerFieldBinding("/submissionId", ServerBindingTokens.SessionSubmissionId, ServerFieldConflictMode.RejectMismatch, CaseInsensitiveComparison: true),
            new ServerFieldBinding("/collectionId", ServerBindingTokens.ContractCollectionId, ServerFieldConflictMode.RejectMismatch),
            new ServerFieldBinding("/contractId", ServerBindingTokens.ContractId, ServerFieldConflictMode.RejectMismatch, CaseInsensitiveComparison: true),
            new ServerFieldBinding("/contractVersion", ServerBindingTokens.ContractVersion, ServerFieldConflictMode.RejectMismatch),
            new ServerFieldBinding("/schemaVersion", ServerBindingTokens.ContractEnvelopeSchemaVersion, ServerFieldConflictMode.RejectMismatch),
            new ServerFieldBinding("/createdAt", ServerBindingTokens.SessionCreatedAtUtc, ServerFieldConflictMode.Overwrite),
            new ServerFieldBinding("/submittedAt", ServerBindingTokens.ClockUtcNow, ServerFieldConflictMode.Overwrite, FinaliseOnly: true),
            new ServerFieldBinding("/submittedBy/userId", ServerBindingTokens.ActorId, ServerFieldConflictMode.Overwrite, RequireAuthenticatedActor: true, MaxLength: 128),
            new ServerFieldBinding("/submittedBy/role", ServerBindingTokens.ActorPrimaryRole, ServerFieldConflictMode.Overwrite, RequireAuthenticatedActor: true, MaxLength: 64),
            new ServerFieldBinding("/submittedBy/organisation", ServerBindingTokens.ActorOrganisation, ServerFieldConflictMode.Overwrite, RequireAuthenticatedActor: true, MaxLength: 128)
        ],
        StatusBinding = new ServerStatusBinding(
            TargetPointer: "/status",
            DraftValue: "DRAFT",
            FinaliseValue: "VALIDATED",
            ForbiddenClientValues: ["VALIDATED", "ACCEPTED", "REJECTED"])
    };

    public static FileManifestBinding DefaultFileManifestBinding { get; } = new()
    {
        ArrayPointer = "/evidence",
        FileIdProperty = "evidenceId",
        Sha256Property = "checksumSha256",
        CategoryProperty = "evidenceTag",
        RequireReadyOnFinalise = true
    };

    public static IndirectIdentifierLookup CreateRootEntityIdentifierLookup(string? rootLevel = null)
    {
        return new IndirectIdentifierLookup
        {
            ArrayPointer = "/entities",
            MatchKeyProperty = "entityId",
            MatchValuePointer = "/rootEntityId",
            FallbackMatchProperty = "levelCode",
            FallbackMatchValue = string.IsNullOrWhiteSpace(rootLevel) ? "ESTABLISHMENT" : rootLevel.Trim(),
            FallbackAbsentProperty = "parentEntityId",
            ValueProperty = "businessKey"
        };
    }

    public override string DialectId => Id;

    public override int Priority => 50;

    public override string DisplayName => "DfE EDC Survey Envelope v1";

    public override string Version => "1.1.0";

    public override string Description =>
        "DfE shared EDC Survey Envelope v1.1.0 dialect (Non-CCD, Pre-Survey, and CCD-Core collections).";

    public bool UseNonNullableOptionalProperties => true;

    public ContractDialectCelScopeInfo CelScopeInfo => EdcCelScopeInfo;

    public IReadOnlyDictionary<string, AnalyserCheckSeverity> DefaultCheckSeverities => EdcDefaultCheckSeverities;

    public override bool MatchesOdcsContract(
        JsonObject contractObj,
        IReadOnlyDictionary<string, JsonNode?> topCustomProperties)
    {
        return EdcContractExtractor.IsEdcEnvelopeContract(topCustomProperties);
    }

    public override bool MatchesAttachments(DialectAttachmentBag? dialectAttachments)
    {
        return dialectAttachments.GetEdcContract() is not null || dialectAttachments.GetEdcReferenceData() is not null;
    }

    public override bool MatchesResolvedSchema(ResolvedSchema schema)
    {
        return schema.DialectAttachments.GetEdcContract() is not null;
    }

    public override bool MatchesJsonSchema(JsonObject rootSchemaObj)
    {
        if (rootSchemaObj["properties"] is not JsonObject props ||
            !props.ContainsKey("rootEntityId") ||
            props["entities"] is not JsonObject entitiesSchema)
        {
            return false;
        }

        if (entitiesSchema["items"] is not JsonObject itemsObj)
        {
            return false;
        }

        if (itemsObj["$ref"] is JsonValue refVal &&
            refVal.TryGetValue<string>(out var refStr) &&
            refStr.StartsWith("#/", StringComparison.Ordinal))
        {
            JsonNode? resolved = rootSchemaObj;
            foreach (var seg in refStr[2..].Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (resolved is JsonObject ro && ro.TryGetPropertyValue(seg, out var next))
                {
                    resolved = next;
                }
                else
                {
                    return false;
                }
            }

            itemsObj = resolved as JsonObject ?? itemsObj;
        }

        return itemsObj["properties"] is JsonObject itemProps &&
               itemProps.ContainsKey("entityId") &&
               itemProps.ContainsKey("businessKey");
    }

    public override bool MatchesAnalysisRequest(ContractConsistencyAnalysisRequest request)
    {
        return request.DialectAttachments.GetEdcContract() is not null;
    }

    public override bool MatchesValidationOptions(BusinessRuleValidationOptions options)
    {
        return options.DialectAttachments.GetEdcContract() is not null;
    }

    public DialectAttachmentBag? ExtractContractAttachments(
        JsonObject contractObj,
        JsonObject selectedSchemaObj,
        IReadOnlyDictionary<string, JsonNode?> topCustomProperties,
        bool hasNonStandardDateFormat)
    {
        var contract = EdcContractExtractor.TryExtract(
            contractObj,
            selectedSchemaObj,
            topCustomProperties,
            hasNonStandardDateFormat);

        return contract is not null
            ? EdcDialectAttachments.Create(contract: contract)
            : null;
    }

    public bool TryParseReferenceData(
        JsonObject documentObj,
        string rawYaml,
        out DialectAttachmentBag attachments)
    {
        attachments = DialectAttachmentBag.Empty;

        var kind = documentObj["kind"] is JsonValue kv && kv.TryGetValue<string>(out var kindStr) ? kindStr : null;
        var hasEdcRefMarkers = string.Equals(kind, "EdcReferenceData", StringComparison.OrdinalIgnoreCase) ||
                               documentObj.ContainsKey("elementCatalogue") ||
                               documentObj.ContainsKey("refDataLists");
        if (!hasEdcRefMarkers)
        {
            return false;
        }

        var parsed = EdcContractExtractor.ExtractReferenceData(documentObj, rawYaml);
        if (parsed.IsFailure)
        {
            return false;
        }

        attachments = EdcDialectAttachments.Create(referenceData: parsed.Value);
        return true;
    }

    public override DialectAttachmentBag? MergeCompanionAttachments(
        DialectAttachmentBag? contractAttachments,
        DialectAttachmentBag? referenceDataAttachments)
    {
        var merged = DialectAttachmentBag.Merge(contractAttachments, referenceDataAttachments);
        if (merged is null || merged.IsEmpty)
        {
            return null;
        }

        var contract = merged.GetEdcContract();
        var refData = merged.GetEdcReferenceData();
        if (contract is not null && refData is not null)
        {
            merged = merged.With(EdcDialectAttachments.ContractKey, contract.WithReferenceData(refData));
        }

        return merged;
    }

    public bool PreferOdcsMetadataOverExternalSchema(
        string? externalJsonSchemaId,
        DialectAttachmentBag? dialectAttachments)
    {
        if (dialectAttachments.GetEdcContract() is not null)
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(externalJsonSchemaId) &&
               externalJsonSchemaId.StartsWith("urn:dfe:edc:submission-schema:", StringComparison.OrdinalIgnoreCase);
    }

    public void EnrichParsedSchemaNode(
        string? propertyName,
        JsonObject generatedNode,
        IReadOnlyDictionary<string, JsonNode?> topCustomProperties)
    {
        if (!string.Equals(propertyName, "answer", StringComparison.Ordinal) ||
            generatedNode["properties"] is not JsonObject propsObj)
        {
            return;
        }

        var valueFields = ExtractAnswerValueFieldNames(topCustomProperties);
        var presentValueFields = valueFields.Where(propsObj.ContainsKey).ToList();
        if (presentValueFields.Count == 0)
        {
            return;
        }

        var forbiddenWhenUnknown = new JsonArray();
        foreach (var vf in presentValueFields)
        {
            forbiddenWhenUnknown.Add(new JsonObject
            {
                ["not"] = new JsonObject { ["required"] = new JsonArray { vf } }
            });
        }

        var unknownBranch = new JsonObject
        {
            ["if"] = new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["isUnknown"] = new JsonObject { ["const"] = true }
                },
                ["required"] = new JsonArray { "isUnknown" }
            },
            ["then"] = new JsonObject
            {
                ["allOf"] = forbiddenWhenUnknown
            }
        };

        var oneOfBranches = new JsonArray();
        foreach (var vf in presentValueFields)
        {
            oneOfBranches.Add(new JsonObject
            {
                ["required"] = new JsonArray { vf }
            });
        }

        var answeredBranch = new JsonObject
        {
            ["if"] = new JsonObject
            {
                ["not"] = new JsonObject
                {
                    ["properties"] = new JsonObject
                    {
                        ["isUnknown"] = new JsonObject { ["const"] = true }
                    },
                    ["required"] = new JsonArray { "isUnknown" }
                }
            },
            ["then"] = new JsonObject
            {
                ["oneOf"] = oneOfBranches
            }
        };

        generatedNode["allOf"] = new JsonArray { unknownBranch, answeredBranch };
    }

    public SchemaFilePolicy? EnrichFilePolicy(
        SchemaFilePolicy? filePolicy,
        IReadOnlyDictionary<string, JsonNode?> topCustomProperties)
    {
        if (filePolicy is not { Enabled: true })
        {
            return filePolicy;
        }

        var updated = filePolicy;
        if (updated.Categories is not { Count: > 0 } &&
            topCustomProperties.TryGetValue("evidenceTags", out var tagsNode) &&
            tagsNode is JsonArray tagsArr &&
            tagsArr.Count > 0)
        {
            var derivedCategories = new List<SchemaFileCategoryPolicy>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tagItem in tagsArr)
            {
                if (tagItem is JsonValue tv &&
                    tv.TryGetValue<string>(out var tagName) &&
                    !string.IsNullOrWhiteSpace(tagName) &&
                    seen.Add(tagName.Trim()))
                {
                    derivedCategories.Add(new SchemaFileCategoryPolicy { Name = tagName.Trim() });
                }
            }

            if (derivedCategories.Count > 0)
            {
                updated = updated with { Categories = derivedCategories };
            }
        }

        if (updated.ManifestBinding is null)
        {
            updated = updated with { ManifestBinding = DefaultFileManifestBinding };
        }

        return updated.Normalise();
    }

    public SchemaIdentifierConfig? GetDefaultIdentifierConfig(
        ResolvedSchema? schema = null,
        DialectAttachmentBag? dialectAttachments = null)
    {
        var contract = dialectAttachments.GetEdcContract() ?? schema?.DialectAttachments.GetEdcContract();
        var rootLevel = contract?.RootLevel ?? "ESTABLISHMENT";
        return new SchemaIdentifierConfig
        {
            Type = "URN",
            JsonPointer = null,
            IndirectLookup = CreateRootEntityIdentifierLookup(rootLevel),
            Required = true
        };
    }

    public IReadOnlyList<KeyedArrayMergeRule> GetDefaultKeyedArrayMergeRules(ResolvedSchema? schema = null)
    {
        return DefaultKeyedArrayMergeRules;
    }

    public ServerEnvelopePolicy? GetDefaultServerEnvelopePolicy(ResolvedSchema? schema = null)
    {
        return DefaultServerEnvelopePolicy;
    }

    public IReadOnlyDictionary<string, string?> GetServerBindingTokens(ResolvedSchema schema)
    {
        var contract = schema.DialectAttachments.GetEdcContract();
        if (contract is null)
        {
            return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        }

        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [ServerBindingTokens.ContractCollectionId] = contract.Collection.Id,
            [ServerBindingTokens.ContractId] = contract.ContractId,
            [ServerBindingTokens.ContractVersion] = schema.Metadata.SemanticVersion ?? contract.ContractVersion,
            [ServerBindingTokens.ContractEnvelopeSchemaVersion] = contract.Envelope.SchemaVersion
        };
    }

    public FileManifestBinding? GetDefaultFileManifestBinding(ResolvedSchema? schema = null)
    {
        return DefaultFileManifestBinding;
    }

    public bool HasAdditionalRules(BusinessRuleValidationOptions options)
    {
        return options.DialectAttachments.GetEdcContract() is { Questions.Count: > 0 };
    }

    public int GetAdditionalRuleCount(ResolvedSchema schema)
    {
        return schema.DialectAttachments.GetEdcContract()?.Questions.Sum(q => q.Validation.Count) ?? 0;
    }

    public IReadOnlyList<string> GetAdditionalRuleEngines(ResolvedSchema schema)
    {
        return schema.DialectAttachments.GetEdcContract() is { Questions.Count: > 0 } contract
            ? [contract.Envelope.RuleEngine]
            : [];
    }

    public void ExtractPayloadEntities(PayloadEntityExtractionContext context)
    {
        if (context.RootObject["entities"] is JsonArray entities)
        {
            foreach (var entity in entities.OfType<JsonObject>())
            {
                var levelCode = TryGetString(entity["levelCode"]);
                var entityId = TryGetString(entity["entityId"]);
                var businessKey = TryGetString(entity["businessKey"]);
                var refCode = entity["reference"] is JsonObject refObj ? TryGetString(refObj["code"]) : null;

                if (string.Equals(levelCode, "SITE", StringComparison.OrdinalIgnoreCase))
                {
                    context.AddSiteId(entityId);
                    context.AddSiteId(refCode);
                    context.AddSiteId(businessKey);
                }
                else if (string.Equals(levelCode, "BLOCK", StringComparison.OrdinalIgnoreCase))
                {
                    context.AddBlockId(entityId);
                    context.AddBlockId(refCode);
                    context.AddBlockId(businessKey);
                }
            }
        }

        if (context.RootObject["evidence"] is JsonArray evidenceList)
        {
            foreach (var ev in evidenceList.OfType<JsonObject>())
            {
                context.AddEvidenceId(TryGetString(ev["evidenceId"]));
            }
        }
    }

    private static IReadOnlyList<string> ExtractAnswerValueFieldNames(IReadOnlyDictionary<string, JsonNode?> topCustomProps)
    {
        if (!topCustomProps.TryGetValue("envelope", out var envNode) ||
            envNode is not JsonObject envObj ||
            envObj["answerValueField"] is not JsonObject avfObj)
        {
            return [];
        }

        var fields = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, valueNode) in avfObj)
        {
            if (valueNode is JsonValue jv &&
                jv.TryGetValue<string>(out var fieldName) &&
                !string.IsNullOrWhiteSpace(fieldName) &&
                seen.Add(fieldName))
            {
                fields.Add(fieldName);
            }
        }

        return fields;
    }

    private static string? TryGetString(JsonNode? node)
    {
        return node is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : null;
    }
}
