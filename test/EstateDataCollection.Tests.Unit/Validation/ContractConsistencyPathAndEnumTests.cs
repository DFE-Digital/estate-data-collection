using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.Validation.Consistency;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Validation;

public sealed class ContractConsistencyPathAndEnumTests
{
    private readonly ContractConsistencyAnalyser _sut = TestValidationFactory.CreateContractConsistencyAnalyser();

    internal const string SampleSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["urn", "siteStatus", "repairQuantity"],
      "properties": {
        "urn": { "type": "integer", "minimum": 1 },
        "siteStatus": {
          "type": "string",
          "enum": ["Open", "Closed", "Mothballed"]
        },
        "repairQuantity": { "type": "number", "minimum": 0, "maximum": 100 },
        "notes": { "type": "string" },
        "sites": {
          "type": "array",
          "items": {
            "type": "object",
            "properties": {
              "siteName": { "type": "string" },
              "productType": { "type": "string" }
            }
          }
        },
        "elements": {
          "type": "array",
          "items": {
            "type": "object",
            "properties": {
              "productType": { "type": "string" },
              "occurrences": {
                "type": "array",
                "items": {
                  "type": "object",
                  "properties": {
                    "surveyLevel": { "type": "string" },
                    "conditionGrade": { "type": "string" }
                  }
                }
              }
            }
          }
        }
      }
    }
    """;

    private const string CdcLikeSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "additionalProperties": false,
      "properties": {
        "elements": {
          "type": "array",
          "items": {
            "type": "object",
            "properties": {
              "id": { "type": "string" },
              "occurrences": {
                "type": "array",
                "items": {
                  "type": "object",
                  "properties": {
                    "id": { "type": "string" },
                    "condition_grade": { "type": "string", "enum": ["A", "B", "C", "D"] },
                    "replacement": {
                      "type": "object",
                      "additionalProperties": false,
                      "properties": {
                        "rem_life": { "type": "integer", "minimum": 0 },
                        "replacement_quantity": { "type": "number", "minimum": 0 },
                        "replacement_rate": { "type": "number", "minimum": 0 }
                      }
                    },
                    "repairs": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "additionalProperties": false,
                        "properties": {
                          "id": { "type": "string" },
                          "repair_quantity": { "type": "number" },
                          "repair_rate": { "type": "number" },
                          "estimated_cost": { "type": "number" }
                        }
                      }
                    }
                  }
                }
              }
            }
          }
        },
        "answers": {
          "type": "array",
          "items": {
            "type": "object",
            "properties": {
              "id": { "type": "string" },
              "asset_id": { "type": "string" },
              "asset_type": { "type": "string", "enum": ["site", "block", "floor", "space", "element"] },
              "value": {},
              "value_type": { "type": "string", "enum": ["text", "number", "boolean", "lookup_list", "date"] },
              "evidence": {
                "type": "array",
                "items": {
                  "type": "object",
                  "required": ["id"],
                  "properties": {}
                }
              }
            }
          }
        },
        "closedEmpty": {
          "type": "object",
          "additionalProperties": false,
          "properties": {}
        }
      }
    }
    """;

    [Fact]
    public void Analyze_Should_Flag_Missing_Rule_Path_With_Fuzzy_Suggestion()
    {
        // Arrange
        BusinessRule[] rules =
        [
            new()
            {
                Id = "R-PATH-TYPO",
                Engine = "cel",
                Path = "repairQuantty",
                Severity = RuleSeverity.Error,
                Implementation = "this >= 0"
            }
        ];

        // Act
        var report = _sut.Analyse(SampleSchemaJson, rules);

        // Assert
        report.Errors.Should().NotBeEmpty();
        report.Findings.Should().ContainSingle(f =>
            f.RuleId == "R-PATH-TYPO" &&
            f.Severity == RuleSeverity.Error &&
            f.Message.Contains("repairQuantity"));
    }

    [Fact]
    public void Analyze_Should_Flag_Field_Casing_Mismatch_With_Suggestion()
    {
        // Arrange
        BusinessRule[] rules =
        [
            new()
            {
                Id = "R-CASING-1",
                Engine = "jsonlogic",
                Path = "/",
                Severity = RuleSeverity.Error,
                Implementation = JsonNode.Parse("""{">":[{"var":"siteStatus"},""]}""")
            },
            new()
            {
                Id = "R-CASING-2",
                Engine = "jsonlogic",
                Path = "/",
                Severity = RuleSeverity.Error,
                Implementation = JsonNode.Parse("""{">=":[{"var":"repairquantity"},0]}""")
            }
        ];

        // Act
        var report = _sut.Analyse(SampleSchemaJson, rules);

        // Assert
        report.Findings.Should().Contain(f =>
            f.RuleId == "R-CASING-2" &&
            f.Severity == RuleSeverity.Error &&
            f.Message.Contains("repairQuantity"));
    }

    [Fact]
    public void Analyze_Should_Flag_Enum_Literal_Mismatch_In_JsonLogic_And_Cel()
    {
        // Arrange
        BusinessRule[] rules =
        [
            new()
            {
                Id = "R-ENUM-JL",
                Engine = "jsonlogic",
                Path = "/",
                Severity = RuleSeverity.Error,
                Implementation = JsonNode.Parse("""{"==":[{"var":"siteStatus"},"open"]}""")
            },
            new()
            {
                Id = "R-ENUM-CEL",
                Engine = "cel",
                Path = "/",
                Severity = RuleSeverity.Error,
                Implementation = "this.siteStatus in ['Open', 'Archived']"
            }
        ];

        // Act
        var report = _sut.Analyse(SampleSchemaJson, rules);

        // Assert
        report.Findings.Should().Contain(f =>
            f.RuleId == "R-ENUM-JL" &&
            f.Severity == RuleSeverity.Error &&
            f.Message.Contains("Did you mean 'Open'"));
        report.Findings.Should().Contain(f =>
            f.RuleId == "R-ENUM-CEL" &&
            f.Severity == RuleSeverity.Error &&
            f.Message.Contains("Archived"));
    }

    [Fact]
    public void Analyze_Should_Catch_Missing_Cel_Method_Receiver_Field_And_Validate_Comprehension_Loops()
    {
        // Arrange
        BusinessRule[] rules =
        [
            new()
            {
                Id = "R-CEL-METHOD-BAD",
                Engine = "cel",
                Path = "/",
                Severity = RuleSeverity.Error,
                Implementation = "this.badField.contains('abc')"
            },
            new()
            {
                Id = "R-CEL-LOOP-OK",
                Engine = "cel",
                Path = "/",
                Severity = RuleSeverity.Error,
                Implementation = "this.sites.all(s, s.siteName != '')"
            },
            new()
            {
                Id = "R-CEL-LOOP-BAD",
                Engine = "cel",
                Path = "/",
                Severity = RuleSeverity.Error,
                Implementation = "this.sites.all(s, s.missingSiteProp != '')"
            }
        ];

        // Act
        var report = _sut.Analyse(SampleSchemaJson, rules);

        // Assert
        report.Findings.Should().Contain(f => f.RuleId == "R-CEL-METHOD-BAD" && f.Severity == RuleSeverity.Error);
        report.Findings.Should().NotContain(f => f.RuleId == "R-CEL-LOOP-OK");
        report.Findings.Should().Contain(f => f.RuleId == "R-CEL-LOOP-BAD" && f.Severity == RuleSeverity.Error);
    }

    [Fact]
    public void Analyze_Should_Resolve_NonArray_Leaf_Parent_And_MergedObject_Scopes_With_JsonLogic_Length()
    {
        // Arrange — mirrors RuleTargetResolver runtime semantics for non-array leaf paths
        BusinessRule[] rules =
        [
            new()
            {
                Id = "RULE-CONDITION-GRADE-D",
                Engine = "jsonlogic",
                Path = "elements[].occurrences[].repairs",
                Severity = RuleSeverity.Error,
                Assert = JsonNode.Parse("""{"or":[{"!=":[{"var":"condition_grade"},"D"]},{">":[{"var":"repairs.length"},0]}]}""")
            },
            new()
            {
                Id = "RULE-REPLACEMENT-COST-REQUIRED",
                Engine = "jsonlogic",
                Path = "elements[].occurrences[].replacement",
                Severity = RuleSeverity.Error,
                Assert = JsonNode.Parse("""{"or":[{">":[{"var":"replacement.rem_life"},5]},{"and":[{">":[{"var":"replacement.replacement_quantity"},0]},{">":[{"var":"replacement.replacement_rate"},0]}]}]}""")
            },
            new()
            {
                Id = "RULE-REPLACEMENT-MERGED-CHILD-CEL",
                Engine = "cel",
                Path = "elements[].occurrences[].replacement",
                Severity = RuleSeverity.Error,
                Implementation = "this.condition_grade != 'D' || (this.rem_life >= 0 && $parent.condition_grade == 'D')"
            },
            new()
            {
                Id = "RULE-REPAIR-COST-CALCULATION",
                Engine = "jsonlogic",
                Path = "elements[].occurrences[].repairs[].estimated_cost",
                Severity = RuleSeverity.Error,
                Assert = JsonNode.Parse("""{"==":[{"var":"estimated_cost"},{"*":[{"var":"repair_quantity"},{"var":"repair_rate"}]}]}""")
            },
            new()
            {
                Id = "RULE-LENGTH-TYPO",
                Engine = "jsonlogic",
                Path = "elements[].occurrences[].repairs",
                Severity = RuleSeverity.Error,
                Assert = JsonNode.Parse("""{">":[{"var":"repairs_typo.length"},0]}""")
            }
        ];

        // Act
        var report = _sut.Analyse(CdcLikeSchemaJson, rules);

        // Assert
        report.Findings.Should().NotContain(f => f.RuleId == "RULE-CONDITION-GRADE-D");
        report.Findings.Should().NotContain(f => f.RuleId == "RULE-REPLACEMENT-COST-REQUIRED");
        report.Findings.Should().NotContain(f => f.RuleId == "RULE-REPLACEMENT-MERGED-CHILD-CEL");
        report.Findings.Should().NotContain(f => f.RuleId == "RULE-REPAIR-COST-CALCULATION");
        report.Findings.Should().ContainSingle(f =>
            f.RuleId == "RULE-LENGTH-TYPO" &&
            f.Severity == RuleSeverity.Error &&
            f.Message.Contains("repairs_typo.length") &&
            f.Message.Contains("scope 'elements[].occurrences[]'"));
    }

    [Fact]
    public void Analyze_Should_Handle_Required_Fields_On_Empty_Open_Properties_And_Reject_Closed_Empty_Objects()
    {
        // Arrange
        BusinessRule[] rules =
        [
            new()
            {
                Id = "RULE-EVIDENCE-REFERENCE",
                Engine = "jsonlogic",
                Path = "answers[].evidence[].id",
                Severity = RuleSeverity.Error,
                Assert = JsonNode.Parse("""{"in":[{"var":"id"},{"var":"valid_evidence_ids"}]}""")
            },
            new()
            {
                Id = "RULE-CLOSED-EMPTY-BAD",
                Engine = "cel",
                Path = "closedEmpty.anything",
                Severity = RuleSeverity.Error,
                Implementation = "this != null"
            }
        ];

        // Act
        var report = _sut.Analyse(CdcLikeSchemaJson, rules);

        // Assert
        report.Findings.Should().NotContain(f => f.RuleId == "RULE-EVIDENCE-REFERENCE");
        report.Findings.Should().ContainSingle(f =>
            f.RuleId == "RULE-CLOSED-EMPTY-BAD" &&
            f.Severity == RuleSeverity.Error);
    }

    [Fact]
    public void Analyze_Should_Allow_SurveyAnswerContextEnricher_Fields_And_Report_Scope_And_Alternate_Locations()
    {
        // Arrange
        BusinessRule[] rules =
        [
            new()
            {
                Id = "RULE-ANSWER-VALUE-TYPE",
                Engine = "jsonlogic",
                Path = "answers[].value",
                Severity = RuleSeverity.Error,
                Assert = JsonNode.Parse("""{"or":[{"and":[{"==":[{"var":"value_type"},"number"]},{"==":[{"var":"value_is_numeric"},true]}]},{"and":[{"==":[{"var":"value_type"},"boolean"]},{"==":[{"var":"value_is_boolean"},true]}]},{"==":[{"var":"value_type"},"text"]}]}""")
            },
            new()
            {
                Id = "RULE-QUESTION-ASSET-TYPE",
                Engine = "jsonlogic",
                Path = "answers[].asset_type",
                Severity = RuleSeverity.Error,
                Assert = JsonNode.Parse("""{"==":[{"var":"asset_type"},{"var":"question.expected_asset_type"}]}""")
            },
            new()
            {
                Id = "RULE-REPLACEMENT-LIFE-BROKEN-PATH",
                Engine = "jsonlogic",
                Path = "elements[].occurrences[].replacement.rem_life",
                Severity = RuleSeverity.Error,
                Assert = JsonNode.Parse("""{"or":[{"!=":[{"var":"condition_grade"},"D"]},{"!=":[{"var":"replacement.rem_life"},null]}]}""")
            },
            new()
            {
                Id = "RULE-EVIDENCE-REQUIRED-MISSING-GRADE",
                Engine = "jsonlogic",
                Path = "answers[].evidence",
                Severity = RuleSeverity.Error,
                Assert = JsonNode.Parse("""{"or":[{"!in":[{"var":"condition_grade"},["C","D"]]},{">":[{"var":"evidence.length"},0]}]}""")
            }
        ];

        // Act
        var report = _sut.Analyse(CdcLikeSchemaJson, rules);

        // Assert
        report.Findings.Should().NotContain(f => f.RuleId == "RULE-ANSWER-VALUE-TYPE");
        report.Findings.Should().NotContain(f => f.RuleId == "RULE-QUESTION-ASSET-TYPE");
        report.Findings.Should().Contain(f =>
            f.RuleId == "RULE-REPLACEMENT-LIFE-BROKEN-PATH" &&
            f.Message.Contains("condition_grade") &&
            f.Message.Contains("scope 'elements[].occurrences[].replacement'") &&
            f.Message.Contains("Found elsewhere in schema at: 'elements[].occurrences[].condition_grade'"));
        report.Findings.Should().Contain(f =>
            f.RuleId == "RULE-REPLACEMENT-LIFE-BROKEN-PATH" &&
            f.Message.Contains("replacement.rem_life") &&
            f.Message.Contains("scope 'elements[].occurrences[].replacement'") &&
            f.Message.Contains("Found elsewhere in schema at: 'elements[].occurrences[].replacement.rem_life'"));
        report.Findings.Should().ContainSingle(f =>
            f.RuleId == "RULE-EVIDENCE-REQUIRED-MISSING-GRADE" &&
            f.Message.Contains("condition_grade") &&
            f.Message.Contains("scope 'answers[]'") &&
            f.Message.Contains("Found elsewhere in schema at: 'elements[].occurrences[].condition_grade'"));
    }
}
