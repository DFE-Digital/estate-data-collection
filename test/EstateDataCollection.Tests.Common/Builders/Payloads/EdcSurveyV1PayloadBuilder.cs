using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Tests.Common.Builders.Contracts;

namespace EstateDataCollection.Tests.Common.Builders.Payloads;

public sealed record EdcSurveyV1InvalidCase(
    string CaseName,
    string ExpectedRuleId,
    string Description,
    Func<JsonObject> BuildPayload);

/// <summary>
/// Pure in-memory JSON payload builder for EDC Survey Envelope v1.1.0 tests, supplying valid
/// complete/minimal payloads and all 27 targeted invalid mutation scenarios with zero disk I/O.
/// </summary>
public static class EdcSurveyV1PayloadBuilder
{
    public const string DefaultUrn = "100000";
    public const string DefaultEvidenceId = "01941234-5678-7abc-8def-012345678901";

    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = false };

    public static string BuildCompletePayloadJson() => BuildCompletePayload().ToJsonString(SerializerOptions);

    public static string BuildMinimalPayloadJson() => BuildMinimalPayload().ToJsonString(SerializerOptions);

    public static JsonObject BuildMinimalPayload()
    {
        return new JsonObject
        {
            ["schemaVersion"] = EdcSurveyV1ContractBuilder.DefaultEnvelopeSchemaVersion,
            ["submissionId"] = "01941234-5678-7abc-8def-0123456789aa",
            ["collectionId"] = EdcSurveyV1ContractBuilder.DefaultCollectionId,
            ["contractId"] = EdcSurveyV1ContractBuilder.DefaultContractId,
            ["contractVersion"] = EdcSurveyV1ContractBuilder.DefaultContractVersion,
            ["rootEntityId"] = "est-1",
            ["status"] = "SUBMITTED",
            ["createdAt"] = "2026-10-01T09:00:00Z",
            ["submittedAt"] = "2026-10-15T12:00:00Z",
            ["submittedBy"] = new JsonObject
            {
                ["userId"] = "surveyor-1",
                ["role"] = "TA_BS",
                ["organisation"] = "Test Surveyor Org"
            },
            ["entities"] = new JsonArray
            {
                new JsonObject
                {
                    ["entityId"] = "est-1",
                    ["levelCode"] = "ESTABLISHMENT",
                    ["businessKey"] = DefaultUrn
                },
                new JsonObject
                {
                    ["entityId"] = "site-1",
                    ["levelCode"] = "SITE",
                    ["parentEntityId"] = "est-1",
                    ["businessKey"] = $"{DefaultUrn}-EFA1",
                    ["reference"] = new JsonObject { ["listId"] = "SITE_REF", ["code"] = "EFA1" }
                }
            },
            ["answerSets"] = new JsonArray
            {
                new JsonObject
                {
                    ["answerSetId"] = "as-est-01",
                    ["entityId"] = "est-1",
                    ["sectionId"] = "NC-01",
                    ["answers"] = new JsonArray
                    {
                        Answer("ans-001", "Q-NC001", "QP-NC001", "valueText", "Oakwood Primary School"),
                        Answer("ans-002", "Q-NC002", "QP-NC002", "valueCode", "NO"),
                        Answer("ans-008", "Q-NC008", "QP-NC008", "valueText", DefaultUrn)
                    }
                }
            }
        };
    }

    public static JsonObject BuildCompletePayload()
    {
        return new JsonObject
        {
            ["schemaVersion"] = EdcSurveyV1ContractBuilder.DefaultEnvelopeSchemaVersion,
            ["submissionId"] = "01941234-5678-7abc-8def-0123456789ab",
            ["collectionId"] = EdcSurveyV1ContractBuilder.DefaultCollectionId,
            ["contractId"] = EdcSurveyV1ContractBuilder.DefaultContractId,
            ["contractVersion"] = EdcSurveyV1ContractBuilder.DefaultContractVersion,
            ["rootEntityId"] = "est-1",
            ["status"] = "SUBMITTED",
            ["createdAt"] = "2026-10-01T09:00:00Z",
            ["submittedAt"] = "2026-10-15T12:00:00Z",
            ["submittedBy"] = new JsonObject
            {
                ["userId"] = "surveyor-1",
                ["role"] = "TA_BS",
                ["organisation"] = "Test Surveyor Org"
            },
            ["entities"] = new JsonArray
            {
                new JsonObject
                {
                    ["entityId"] = "est-1",
                    ["levelCode"] = "ESTABLISHMENT",
                    ["businessKey"] = DefaultUrn
                },
                new JsonObject
                {
                    ["entityId"] = "site-1",
                    ["levelCode"] = "SITE",
                    ["parentEntityId"] = "est-1",
                    ["businessKey"] = $"{DefaultUrn}-EFA1",
                    ["reference"] = new JsonObject { ["listId"] = "SITE_REF", ["code"] = "EFA1" }
                },
                new JsonObject
                {
                    ["entityId"] = "block-1",
                    ["levelCode"] = "BLOCK",
                    ["parentEntityId"] = "site-1",
                    ["businessKey"] = $"{DefaultUrn}-EFA1-EFAA",
                    ["reference"] = new JsonObject { ["listId"] = "BLOCK_REF", ["code"] = "EFAA" }
                },
                new JsonObject
                {
                    ["entityId"] = "floor-1",
                    ["levelCode"] = "FLOOR",
                    ["parentEntityId"] = "block-1",
                    ["businessKey"] = $"{DefaultUrn}-EFA1-EFAA-GF"
                },
                new JsonObject
                {
                    ["entityId"] = "elem-1",
                    ["levelCode"] = "ELEMENT",
                    ["parentEntityId"] = "block-1",
                    ["businessKey"] = $"{DefaultUrn}-EFA1-EFAA-EL01",
                    ["elementCode"] = "TBC-EL01",
                    ["tags"] = new JsonArray
                    {
                        new JsonObject { ["listId"] = "CDR_ELEMENT", ["code"] = "TBC_E" },
                        new JsonObject { ["listId"] = "CDR_SUB_ELEMENT", ["code"] = "TBC_SE" },
                        new JsonObject { ["listId"] = "CDR_CONSTRUCTION_TYPE", ["code"] = "TBC_CT" },
                        new JsonObject { ["listId"] = "CDR_STRUCTURAL_ELEMENT", ["code"] = "TBC_STR" }
                    }
                },
                new JsonObject
                {
                    ["entityId"] = "issue-1",
                    ["levelCode"] = "ISSUE",
                    ["parentEntityId"] = "est-1",
                    ["businessKey"] = "SI01"
                },
                new JsonObject
                {
                    ["entityId"] = "flood-1",
                    ["levelCode"] = "FLOOD_EVENT",
                    ["parentEntityId"] = "site-1",
                    ["businessKey"] = "FL01"
                }
            },
            ["answerSets"] = new JsonArray
            {
                new JsonObject
                {
                    ["answerSetId"] = "as-est-01",
                    ["entityId"] = "est-1",
                    ["sectionId"] = "NC-01",
                    ["answers"] = new JsonArray
                    {
                        Answer("ans-001", "Q-NC001", "QP-NC001", "valueText", "Oakwood Primary School"),
                        Answer("ans-002", "Q-NC002", "QP-NC002", "valueCode", "YES"),
                        Answer("ans-003", "Q-NC003", "QP-NC003", "valueText", "Propping installed and monitored"),
                        Answer("ans-004", "Q-NC004", "QP-NC004", "valueInteger", 2),
                        Answer("ans-005", "Q-NC005", "QP-NC005", "valueDate", "2026-09-01"),
                        Answer("ans-006", "Q-NC006", "QP-NC006", "valueText", "Short valid note"),
                        Answer("ans-007", "Q-NC007", "QP-NC007", "valueCode", "YES"),
                        Answer("ans-008", "Q-NC008", "QP-NC008", "valueText", DefaultUrn),
                        Answer("ans-009", "Q-NC009", "QP-NC009", "valueNumber", 1.25),
                        Answer("ans-010", "Q-NC010", "QP-NC010", "valueText", "Clean surveyor remarks without markup."),
                        Answer("ans-013", "Q-NC013", "QP-NC013", "valueCodes", new JsonArray { "EFA1" }),
                        Answer("ans-016", "Q-NC016", "QP-NC016", "valueInteger", 2),
                        Answer("ans-017a", "Q-NC017", "QP-NC017", "valueText", "ASSET-001"),
                        Answer("ans-017b", "Q-NC017", "QP-NC017", "valueText", "ASSET-002"),
                        Answer("ans-018", "Q-NC018", "QP-NC018", "valueDate", "2026-09-01"),
                        Answer("ans-019", "Q-NC019", "QP-NC019", "valueDate", "2026-09-05")
                    }
                },
                new JsonObject
                {
                    ["answerSetId"] = "as-site-02",
                    ["entityId"] = "site-1",
                    ["sectionId"] = "NC-02",
                    ["answers"] = new JsonArray
                    {
                        Answer("ans-011", "Q-NC011", "QP-NC011", "valueCode", "EFA1"),
                        Answer("ans-014", "Q-NC014", "QP-NC014", "valueCodes", new JsonArray { "EFAA" })
                    }
                },
                new JsonObject
                {
                    ["answerSetId"] = "as-block-03",
                    ["entityId"] = "block-1",
                    ["sectionId"] = "NC-03",
                    ["answers"] = new JsonArray
                    {
                        Answer("ans-015", "Q-NC015", "QP-NC015", "valueText", "C")
                    }
                },
                new JsonObject
                {
                    ["answerSetId"] = "as-issue-04",
                    ["entityId"] = "issue-1",
                    ["sectionId"] = "NC-04",
                    ["answers"] = new JsonArray
                    {
                        Answer("ans-012", "Q-NC012", "QP-NC012", "valueText", "SI01"),
                        Answer("ans-020", "Q-NC020", "QP-NC020", "valueText", "Roof beam crack")
                    }
                },
                new JsonObject
                {
                    ["answerSetId"] = "as-flood-05",
                    ["entityId"] = "flood-1",
                    ["sectionId"] = "NC-05",
                    ["answers"] = new JsonArray
                    {
                        Answer("ans-022", "Q-NC022", "QP-NC022", "valueParts", new JsonObject
                        {
                            ["startDate"] = "2025-11-01",
                            ["finishDate"] = "2025-11-03"
                        })
                    }
                }
            },
            ["evidence"] = new JsonArray
            {
                new JsonObject
                {
                    ["evidenceId"] = DefaultEvidenceId,
                    ["evidenceTag"] = "RAAC",
                    ["fileName"] = "raac-panel.jpg",
                    ["mediaType"] = "image/jpeg",
                    ["sizeBytes"] = 2048,
                    ["checksumSha256"] = new string('a', 64),
                    ["storageUri"] = "blob://evidence/raac-panel.jpg",
                    ["links"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["targetType"] = "answer",
                            ["targetId"] = "ans-007",
                            ["questionId"] = "Q-NC007"
                        }
                    }
                }
            }
        };
    }

    public static IReadOnlyList<EdcSurveyV1InvalidCase> GetAll27InvalidCases() =>
    [
        new("01-missing-mandatory-answer", "VR-MAND", "A required (Mandatory = Y) answer is left out.",
            () => MutateComplete(doc => RemoveAnswer(doc, "as-est-01", "ans-001"))),

        new("02-missing-conditional-answer", "VR-COND", "A conditionally required answer is left out although its condition is met.",
            () => MutateComplete(doc => RemoveAnswer(doc, "as-est-01", "ans-003"))),

        new("03-answer-code-not-in-list", "STR-ANSWER-LIST", "A single-select answer uses a code that is not in its list.",
            () => MutateComplete(doc => FindAnswer(doc, "as-est-01", "ans-002")["valueCode"] = "INVALID_CODE")),

        new("04-block-under-establishment", "STR-ENTITY-PARENT-LEVEL", "A block is placed directly under the establishment instead of a site.",
            () => MutateComplete(doc => FindEntity(doc, "block-1")["parentEntityId"] = "est-1")),

        new("05-number-sent-as-text", "STR-ANSWER-VALUE-TYPE", "A number question is answered in valueText.",
            () => MutateComplete(doc =>
            {
                var ans = FindAnswer(doc, "as-est-01", "ans-004");
                ans.Remove("valueInteger");
                ans["valueText"] = "two";
            })),

        new("06-two-value-fields", "JSON-SCHEMA", "One answer carries two value fields.",
            () => MutateComplete(doc => FindAnswer(doc, "as-est-01", "ans-001")["valueInteger"] = 42)),

        new("07-negative-number", "VR-NONNEG", "A quantity that cannot be negative is -5.",
            () => MutateComplete(doc => FindAnswer(doc, "as-est-01", "ans-004")["valueInteger"] = -5)),

        new("08-date-in-future", "VR-NOT-FUTURE", "A date that cannot be in the future is 2099-01-01.",
            () => MutateComplete(doc => FindAnswer(doc, "as-est-01", "ans-005")["valueDate"] = "2099-01-01")),

        new("09-text-too-long", "VR-MAXLEN", "A text answer is longer than its maximum length.",
            () => MutateComplete(doc => FindAnswer(doc, "as-est-01", "ans-006")["valueText"] = new string('X', 80))),

        new("10-required-photo-missing", "VR-EVIDENCE", "A required photo / upload is missing.",
            () => MutateComplete(doc => doc["evidence"] = new JsonArray())),

        new("11-evidence-link-to-nothing", "STR-EVIDENCE-LINK", "A file is linked to an answer that does not exist.",
            () => MutateComplete(doc =>
            {
                var ev = doc["evidence"]!.AsArray()[0]!.AsObject();
                ev["links"]!.AsArray()[0]!.AsObject()["targetId"] = "ans-does-not-exist";
            })),

        new("12-element-tag-missing", "STR-ENTITY-TAGS", "An element record is missing one of its structure tags.",
            () => MutateComplete(doc => FindEntity(doc, "elem-1")["tags"]!.AsArray().RemoveAt(3))),

        new("13-site-answer-on-block", "STR-ANSWERSET-LEVEL", "A site-level question is answered against a block.",
            () => MutateComplete(doc =>
            {
                var blockSet = FindAnswerSet(doc, "as-block-03");
                blockSet["answers"]!.AsArray().Add(Answer("ans-wrong-lvl", "Q-NC011", "QP-NC011", "valueCode", "EFA1"));
            })),

        new("14-wrong-collection-id", "STR-SUB-COLLECTION", "The submission names a different collection.",
            () => MutateComplete(doc => doc["collectionId"] = "OTHER-COLLECTION")),

        new("15-identifier-wrong-format", "VR-PATTERN", "A digits-only identifier (e.g. the URN) contains letters.",
            () => MutateComplete(doc => FindAnswer(doc, "as-est-01", "ans-008")["valueText"] = "ABC123")),

        new("16-too-many-decimal-places", "VR-DECIMALS", "A number limited to 2 decimal places has 3.",
            () => MutateComplete(doc => FindAnswer(doc, "as-est-01", "ans-009")["valueNumber"] = 1.234)),

        new("17-text-contains-markup", "VR-NO-MARKUP", "A plain-text answer contains an HTML script tag.",
            () => MutateComplete(doc => FindAnswer(doc, "as-est-01", "ans-010")["valueText"] = "<script>alert(1)</script>")),

        new("18-own-reference-wrong", "VR-SELF-REF", "A site / block record names another site / block as its own reference.",
            () => MutateComplete(doc => FindAnswer(doc, "as-site-02", "ans-011")["valueCode"] = "EFA2")),

        new("19-issue-id-not-own", "VR-SELF-ID", "An issue record gives an SI that is not its own ID.",
            () => MutateComplete(doc => FindAnswer(doc, "as-issue-04", "ans-012")["valueText"] = "SI99")),

        new("20-location-not-in-submission", "VR-LOCATION", "A selected site / block is not a record in the submission.",
            () => MutateComplete(doc => FindAnswer(doc, "as-est-01", "ans-013")["valueCodes"] = new JsonArray { "EFA2" })),

        new("21-follow-on-not-answered", "VR-FOLLOW-ON", "A block / site is selected but does not answer the follow-on question.",
            () => MutateComplete(doc => RemoveAnswer(doc, "as-block-03", "ans-015"))),

        new("22-asset-id-count-mismatch", "VR-COUNT-MATCH", "The number given is one more than the asset IDs entered.",
            () => MutateComplete(doc => FindAnswer(doc, "as-est-01", "ans-016")["valueInteger"] = 3)),

        new("23-asset-id-repeated", "VR-UNIQUE-ACROSS", "Two asset IDs in the submission are the same.",
            () => MutateComplete(doc => FindAnswer(doc, "as-est-01", "ans-017b")["valueText"] = "ASSET-001")),

        new("24-too-many-records", "VR-MAX-RECORDS", "Six issue records answer a question limited to 5 entries.",
            () => MutateComplete(doc =>
            {
                var entities = doc["entities"]!.AsArray();
                var answerSets = doc["answerSets"]!.AsArray();
                for (var i = 2; i <= 6; i++)
                {
                    var eid = $"issue-{i}";
                    var key = $"SI0{i}";
                    entities.Add(new JsonObject
                    {
                        ["entityId"] = eid,
                        ["levelCode"] = "ISSUE",
                        ["parentEntityId"] = "est-1",
                        ["businessKey"] = key
                    });
                    answerSets.Add(new JsonObject
                    {
                        ["answerSetId"] = $"as-{eid}",
                        ["entityId"] = eid,
                        ["sectionId"] = "NC-04",
                        ["answers"] = new JsonArray
                        {
                            Answer($"ans-issue-{i}", "Q-NC012", "QP-NC012", "valueText", key)
                        }
                    });
                }
            })),

        new("25-finish-before-start", "VR-DATE-AFTER", "A finish date is before its start date.",
            () => MutateComplete(doc => FindAnswer(doc, "as-est-01", "ans-019")["valueDate"] = "2026-08-01")),

        new("26-issue-structural-and-material", "VR-NOT-BOTH", "One issue record answers both structural and material.",
            () => MutateComplete(doc =>
            {
                var issueSet = FindAnswerSet(doc, "as-issue-04");
                issueSet["answers"]!.AsArray().Add(Answer("ans-021", "Q-NC021", "QP-NC021", "valueText", "Fire door defect"));
            })),

        new("27-composite-part-invalid", "VR-PART-CHECK", "A flood event's finish date is before its start date.",
            () => MutateComplete(doc =>
            {
                var parts = FindAnswer(doc, "as-flood-05", "ans-022")["valueParts"]!.AsObject();
                parts["finishDate"] = "2025-10-01";
            }))
    ];

    private static JsonObject MutateComplete(Action<JsonObject> mutate)
    {
        var doc = BuildCompletePayload();
        mutate(doc);
        return doc;
    }

    private static JsonObject Answer(string answerId, string questionId, string placementId, string valueField, JsonNode value) =>
        new()
        {
            ["answerId"] = answerId,
            ["questionId"] = questionId,
            ["placementId"] = placementId,
            [valueField] = value
        };

    private static JsonObject FindEntity(JsonObject doc, string entityId) =>
        doc["entities"]!.AsArray().OfType<JsonObject>().First(e => e["entityId"]!.GetValue<string>() == entityId);

    private static JsonObject FindAnswerSet(JsonObject doc, string answerSetId) =>
        doc["answerSets"]!.AsArray().OfType<JsonObject>().First(s => s["answerSetId"]!.GetValue<string>() == answerSetId);

    private static JsonObject FindAnswer(JsonObject doc, string answerSetId, string answerId) =>
        FindAnswerSet(doc, answerSetId)["answers"]!.AsArray().OfType<JsonObject>().First(a => a["answerId"]!.GetValue<string>() == answerId);

    private static void RemoveAnswer(JsonObject doc, string answerSetId, string answerId)
    {
        var answers = FindAnswerSet(doc, answerSetId)["answers"]!.AsArray();
        for (var i = 0; i < answers.Count; i++)
        {
            if (answers[i] is JsonObject obj && obj["answerId"]?.GetValue<string>() == answerId)
            {
                answers.RemoveAt(i);
                return;
            }
        }
    }
}
