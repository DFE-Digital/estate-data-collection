using AwesomeAssertions;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Dialects.EdcSurveyV1.Models;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Tests.Common.Builders.Contracts;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Edc;

public sealed class EdcGatedContractConsistencyAnalyserTests
{
    [Fact]
    public void Analyse_NonCcd_Contract_With_Seeded_Defects_Should_Detect_All_Known_Contract_Defects_With_Zero_False_Positives()
    {
        // Arrange
        var parsed = EdcTestDataLoader.ParsedNonCcdWithDefects;
        var externalSchema = EdcSurveyV1ContractBuilder.BuildExternalSubmissionSchemaJson();
        var analyser = EdcTestDataLoader.CreateConsistencyAnalyser();

        // Act
        var report = analyser.Analyse(new ContractConsistencyAnalysisRequest(
            RawSchemaJson: parsed.GeneratedSchemaJson,
            Rules: parsed.ExtractedRules)
        {
            DialectAttachments = EdcDialectAttachments.Create(EdcTestDataLoader.NonCcdContractWithDefects, EdcTestDataLoader.NonCcdReferenceData),
            ExternalSchemaJson = externalSchema
        });

        // Assert — Zero false positives across structural and question rules
        var allMessages = report.Errors.Concat(report.Warnings).ToList();
        allMessages.Where(f => GetCheck(f) == "missing_field").Should().BeEmpty();
        allMessages.Where(f => GetCheck(f) == "unknown_function").Should().BeEmpty();
        allMessages.Where(f => GetCheck(f) == "invalid_function_arity").Should().BeEmpty();
        allMessages.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.CelCompile).Should().BeEmpty();
        allMessages.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.ReferenceDataIntegrity).Should().BeEmpty();
        allMessages.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.DanglingContractRef).Should().BeEmpty();
        allMessages.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.UntranslatedCel).Should().BeEmpty();

        // 1. Seeded oversized picklist codes (> 64 chars) flagged as Error
        var codePatternErrors = report.Errors.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.CodePatternMismatch).ToList();
        codePatternErrors.Should().HaveCount(2);

        // 2. Empty CDR_* lists (4) + ELEMENT.elementRequired vs empty elementCatalogue (1) flagged as Warning by default
        var emptyCatalogueWarnings = report.Warnings.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.EmptyCatalogueConflict).ToList();
        emptyCatalogueWarnings.Should().HaveCount(5);
        report.Errors.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.EmptyCatalogueConflict).Should().BeEmpty();

        // 3. Leaked VR-MAND on Mandatory="N" placement (QP-DEF01) flagged as Warning by default
        var mandatoryWarnings = report.Warnings.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.MandatoryRuleConflict).ToList();
        mandatoryWarnings.Should().Contain(f => (f.Path ?? string.Empty).Contains("QP-DEF01"));
        report.Errors.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.MandatoryRuleConflict).Should().BeEmpty();

        // 4. Format vs rule parameter mismatch (QP-DEF02 Max 1000 characters vs VR-MAXLEN 750)
        var formatMismatchFindings = allMessages.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.FormatRuleMismatch).ToList();
        formatMismatchFindings.Should().Contain(f => (f.Path ?? string.Empty).Contains("QP-DEF02"));

        // 5. allowMultiple: true question (QP-DEF03) using singular answer() in FORMAT rule
        var multiAnswerFindings = allMessages.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.MultiAnswerSingularRule).ToList();
        multiAnswerFindings.Should().Contain(f => (f.Path ?? string.Empty).Contains("QP-DEF03"));

        // 6. Missing explicit exclusive metadata on MULTI_SELECT list used with exclusiveSelected()
        var exclusiveFindings = allMessages.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.MissingExclusiveMetadata).ToList();
        exclusiveFindings.Should().Contain(f => (f.Path ?? string.Empty).Contains("DEFECT_MULTI_NO_EXCLUSIVE"));

        // 7. Schema / envelope drift (non-standard format: yyyy-MM-dd on valueDate)
        var driftFindings = allMessages.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.SchemaEnvelopeDrift).ToList();
        driftFindings.Should().Contain(f => f.Message.Contains("yyyy-MM-dd", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Analyse_Profile_Override_Should_Escalate_EmptyCatalogue_And_MandatoryConflict_To_Error()
    {
        // Arrange
        var parsed = EdcTestDataLoader.ParsedNonCcdWithDefects;
        var analyser = EdcTestDataLoader.CreateConsistencyAnalyser();
        var strictProfile = new ContractAnalyserProfile
        {
            CheckSeverities =
            {
                [EdcAnalyserCheckKeys.EmptyCatalogueConflict] = AnalyserCheckSeverity.Error,
                [EdcAnalyserCheckKeys.MandatoryRuleConflict] = AnalyserCheckSeverity.Error
            }
        };

        // Act
        var report = analyser.Analyse(new ContractConsistencyAnalysisRequest(
            RawSchemaJson: parsed.GeneratedSchemaJson,
            Rules: parsed.ExtractedRules,
            Profile: strictProfile)
        {
            DialectAttachments = EdcDialectAttachments.Create(EdcTestDataLoader.NonCcdContractWithDefects, EdcTestDataLoader.NonCcdReferenceData)
        });

        // Assert
        report.Errors.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.EmptyCatalogueConflict).Should().HaveCount(5);
        report.Warnings.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.EmptyCatalogueConflict).Should().BeEmpty();
        report.Errors.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.MandatoryRuleConflict).Should().NotBeEmpty();
        report.Warnings.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.MandatoryRuleConflict).Should().BeEmpty();
    }

    [Fact]
    public void Analyse_Should_Detect_ReferenceData_Sha256_Mismatch_And_Missing_External_List()
    {
        // Arrange
        var baseContract = EdcTestDataLoader.NonCcdContract;
        var mutatedContract = baseContract with
        {
            RefDataLists =
            [
                .. baseContract.RefDataLists,
                new EdcRefDataList("HUGE_EXTERNAL_LIST", "Huge List", "CLASSIFICATION", "referenceData", 1000, [])
            ]
        };

        var tamperedRefData = EdcTestDataLoader.NonCcdReferenceData with
        {
            RawSha256 = new string('0', 64)
        };

        var analyser = EdcTestDataLoader.CreateConsistencyAnalyser();

        // Act
        var report = analyser.Analyse(new ContractConsistencyAnalysisRequest(
            RawSchemaJson: EdcTestDataLoader.ParsedNonCcd.GeneratedSchemaJson,
            Rules: [])
        {
            DialectAttachments = EdcDialectAttachments.Create(mutatedContract, tamperedRefData)
        });

        // Assert
        var refFindings = report.Errors.Where(f => GetCheck(f) == EdcAnalyserCheckKeys.ReferenceDataIntegrity).ToList();
        refFindings.Should().Contain(f => f.RuleId == "EDC-REFDATA-SHA256");
        refFindings.Should().Contain(f => f.RuleId == "EDC-REFDATA-LIST-MISSING" && f.Message.Contains("HUGE_EXTERNAL_LIST"));
    }

    [Fact]
    public void Analyse_Should_Detect_Dangling_Refs_Untranslated_Cel_Unknown_Functions_And_Bad_Arity()
    {
        // Arrange
        var syntheticContract = new EdcCollectionContract
        {
            ContractId = "edc-synthetic",
            ContractVersion = "1.0.0",
            Collection = new EdcCollectionInfo("EDC-SYN", "Synthetic", "1.0", "DRAFT", "ANNUAL", []),
            Envelope = new EdcEnvelopeInfo("urn:test", "1.1.0", new Dictionary<string, string?> { ["TEXT"] = "valueText" }, "cel"),
            RootLevel = "ESTABLISHMENT",
            LocationLevels =
            [
                new EdcLocationLevel("ESTABLISHMENT", "Establishment", 1, [], [], true, false, false, "physical", true)
            ],
            Sections = [new EdcSection("S-1", "Section 1", "CONTEXTUAL", "ESTABLISHMENT", ["ESTABLISHMENT"], 1)],
            RefDataLists = [new EdcRefDataList("VALID_LIST", "Valid", "ANSWER", null, 1, [new EdcRefDataValue("YES", "Yes", null, 1, string.Empty, string.Empty, true, null)])],
            Questions =
            [
                new EdcQuestionPlacement(
                    Id: "QP-001",
                    QuestionId: "Q-001",
                    SectionId: "S-1",
                    DisplayOrder: 1,
                    FieldRef: "S-1.1",
                    DataItemName: "sample",
                    Text: "Sample",
                    AnswerType: "SINGLE_SELECT",
                    ValueField: "valueCode",
                    AnswerListId: "MISSING_LIST",
                    Unit: null,
                    Format: null,
                    Min: null,
                    Max: null,
                    AllowUnknown: false,
                    AllowMultiple: false,
                    TargetLevel: "ESTABLISHMENT",
                    AppliesToType: null,
                    Mandatory: "Y",
                    Condition: null,
                    ConditionCel: "answer('Q-NOPE') == 'YES'",
                    DataSource: null,
                    Stage: null,
                    Evidence: null,
                    Validation:
                    [
                        new EdcQuestionValidationRule(
                            Id: "RA-1",
                            RuleId: "VR-UNTRANS",
                            Name: "Untranslated",
                            RuleType: "FORMAT",
                            Trigger: "ON_SUBMIT",
                            Severity: "ERROR",
                            Cel: null,
                            CelIssue: "Could not translate pseudo-code",
                            SourceExpression: "CUSTOM_MACRO([Q-001])",
                            Message: "Untranslated",
                            AppliesInSection: "S-1",
                            OverrideAllowed: false,
                            Active: true,
                            Parameters: new Dictionary<string, string>()),
                        new EdcQuestionValidationRule(
                            Id: "RA-2",
                            RuleId: "VR-BADFN",
                            Name: "Bad function",
                            RuleType: "CROSS_FIELD",
                            Trigger: "ON_SUBMIT",
                            Severity: "ERROR",
                            Cel: "bogusCustomFn(answer('Q-001')) && notBlank(answer('Q-001'), 'extra') && answer('Q-001') in active('NO_SUCH_LIST')",
                            CelIssue: null,
                            SourceExpression: null,
                            Message: "Bad fn",
                            AppliesInSection: "S-1",
                            OverrideAllowed: false,
                            Active: true,
                            Parameters: new Dictionary<string, string>())
                    ])
            ]
        };

        var analyser = EdcTestDataLoader.CreateConsistencyAnalyser();

        // Act
        var report = analyser.Analyse(new ContractConsistencyAnalysisRequest(
            RawSchemaJson: """{"type":"object","properties":{"id":{"type":"string"}}}""",
            Rules: [])
        {
            DialectAttachments = EdcDialectAttachments.Create(syntheticContract)
        });

        // Assert
        var allMessages = report.Errors.Concat(report.Warnings).ToList();
        allMessages.Should().Contain(f => GetCheck(f) == EdcAnalyserCheckKeys.DanglingContractRef && f.Message.Contains("MISSING_LIST"));
        allMessages.Should().Contain(f => GetCheck(f) == EdcAnalyserCheckKeys.DanglingContractRef && f.Message.Contains("Q-NOPE"));
        allMessages.Should().Contain(f => GetCheck(f) == EdcAnalyserCheckKeys.DanglingContractRef && f.Message.Contains("NO_SUCH_LIST"));
        allMessages.Should().Contain(f => GetCheck(f) == EdcAnalyserCheckKeys.UntranslatedCel && f.Message.Contains("Could not translate"));
        allMessages.Should().Contain(f => GetCheck(f) == "unknown_function" && f.Message.Contains("bogusCustomFn"));
        allMessages.Should().Contain(f => GetCheck(f) == "invalid_function_arity" && f.Message.Contains("notBlank"));
    }

    private static string? GetCheck(ValidationMessage finding) =>
        finding.Metadata is not null && finding.Metadata.TryGetValue("check", out var c)
            ? c?.ToString()
            : null;
}
