using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Builders.Contracts;
using EstateDataCollection.Tests.Common.Builders.Payloads;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Json.Schema;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Edc;

public sealed class EdcNonCcdGolden29FixtureTests
{
    private static readonly JsonSchemaNetValidator SharedSchemaValidator = TestValidationFactory.CreateJsonSchemaValidator();
    private static readonly QualityRuleCoordinator SharedCoordinator = EdcTestDataLoader.CreateQualityRuleCoordinator();
    private static readonly JsonSchema CompiledNonCcdSchema = JsonSchemaCompiler.Compile(EdcTestDataLoader.ParsedNonCcd.GeneratedSchemaJson);
    private static readonly IReadOnlyDictionary<string, EdcSurveyV1InvalidCase> InvalidCasesByName =
        EdcSurveyV1PayloadBuilder.GetAll27InvalidCases().ToDictionary(c => c.CaseName, StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<object[]> ValidFixtures()
    {
        yield return ["complete", "Every question that applies is answered, for one entity at every level."];
        yield return ["minimal", "Only the required answers (Mandatory Y, and C where the condition is met)."];
    }

    public static IEnumerable<object[]> InvalidFixtures()
    {
        foreach (var invalidCase in EdcSurveyV1PayloadBuilder.GetAll27InvalidCases())
        {
            yield return [invalidCase.CaseName, invalidCase.ExpectedRuleId, invalidCase.Description];
        }
    }

    [Theory]
    [MemberData(nameof(ValidFixtures))]
    public async Task Valid_Golden_Fixture_Should_Pass_Schema_Identifier_And_All_Rules_With_Policy_Allowance(
        string variantName,
        string _)
    {
        // Arrange
        var parsed = EdcTestDataLoader.ParsedNonCcd;
        var mergedAttachments = EdcTestDataLoader.NonCcdMergedAttachments;
        var payloadJson = string.Equals(variantName, "complete", StringComparison.OrdinalIgnoreCase)
            ? EdcSurveyV1PayloadBuilder.BuildCompletePayloadJson()
            : EdcSurveyV1PayloadBuilder.BuildMinimalPayloadJson();

        var policy = new SchemaValidationPolicy().WithAllowEmptyCatalogueTagWarnings();

        var resolvedSchema = new ResolvedSchemaBuilder()
            .WithSchemaJson(parsed.GeneratedSchemaJson)
            .WithRules(parsed.ExtractedRules)
            .ConfigureMetadata(m => m
                .WithName("edc-nonccd")
                .WithSemanticVersion("2.0.0")
                .WithValidationPolicy(policy)
                .WithIdentifierConfig(new SchemaIdentifierConfig { Type = "URN", JsonPointer = null, Required = true }))
            .Build() with
            {
                DialectAttachments = mergedAttachments
            };

        // Act
        var schemaRes = (await SharedSchemaValidator.ValidateAsync(payloadJson, CompiledNonCcdSchema)).ShouldSucceed();
        var idEval = PayloadIdentifierExtractor.Evaluate(payloadJson, resolvedSchema, new ValidationOptions(), EdcTestDataLoader.DialectRegistry);
        var rulesRes = (await SharedCoordinator.ValidateAsync(
            payloadJson,
            parsed.ExtractedRules,
            new BusinessRuleValidationOptions(
                DialectAttachments: mergedAttachments,
                ValidationPolicy: policy,
                OperationKind: WorkflowOperationKind.SubmissionFinalise))).ShouldSucceed();

        // Assert
        schemaRes.IsValid.Should().BeTrue($"valid payload '{variantName}' must pass JSON Schema validation");
        (schemaRes.Errors ?? []).Should().BeEmpty($"valid payload '{variantName}' must pass JSON Schema validation");
        idEval.IsValid.Should().BeTrue();
        idEval.Identifier!.Value.Value.Should().Be(EdcSurveyV1PayloadBuilder.DefaultUrn);

        var blockingErrors = (rulesRes.Errors ?? [])
            .Where(e => e.Severity is RuleSeverity.Error or RuleSeverity.Critical)
            .ToList();
        blockingErrors.Should().BeEmpty(
            $"valid payload '{variantName}' should have 0 blocking errors, but got: " +
            string.Join(" | ", blockingErrors.Select(e => $"{e.RuleId}@{e.PropertyPath}: {e.Message}")));
    }

    [Fact]
    public async Task Valid_Fixture_With_Strict_Default_Policy_Should_Flag_Empty_Cdr_Catalogue_Errors()
    {
        // Arrange — Default policy omits AllowEmptyCatalogueTagWarnings (strict literal CEL)
        var parsed = EdcTestDataLoader.ParsedNonCcd;
        var payloadJson = EdcSurveyV1PayloadBuilder.BuildCompletePayloadJson();

        // Act
        var rulesRes = (await SharedCoordinator.ValidateAsync(
            payloadJson,
            parsed.ExtractedRules,
            new BusinessRuleValidationOptions(
                DialectAttachments: EdcTestDataLoader.NonCcdMergedAttachments,
                ValidationPolicy: new SchemaValidationPolicy(),
                OperationKind: WorkflowOperationKind.SubmissionFinalise))).ShouldSucceed();

        // Assert — Strict CEL reports STR-ENTITY-TAGS & STR-ENTITY-ELEMENT as Error when CDR_* and elementCatalogue are empty
        rulesRes.Errors.Should().Contain(e => e.RuleId == "STR-ENTITY-TAGS" && e.Severity == RuleSeverity.Error);
        rulesRes.Errors.Should().Contain(e => e.RuleId == "STR-ENTITY-ELEMENT" && e.Severity == RuleSeverity.Error);
    }

    [Theory]
    [MemberData(nameof(InvalidFixtures))]
    public async Task Invalid_Golden_Fixture_Should_Fail_With_Expected_RuleId(
        string caseName,
        string expectedRuleId,
        string description)
    {
        // Arrange
        var parsed = EdcTestDataLoader.ParsedNonCcd;
        var mergedAttachments = EdcTestDataLoader.NonCcdMergedAttachments;
        var payloadJson = InvalidCasesByName[caseName].BuildPayload().ToJsonString();
        var policy = new SchemaValidationPolicy().WithAllowEmptyCatalogueTagWarnings();

        // Act
        var schemaRes = (await SharedSchemaValidator.ValidateAsync(payloadJson, CompiledNonCcdSchema)).ShouldSucceed();
        var rulesRes = (await SharedCoordinator.ValidateAsync(
            payloadJson,
            parsed.ExtractedRules,
            new BusinessRuleValidationOptions(
                DialectAttachments: mergedAttachments,
                ValidationPolicy: policy,
                OperationKind: WorkflowOperationKind.SubmissionFinalise))).ShouldSucceed();

        // Assert
        if (string.Equals(expectedRuleId, "JSON-SCHEMA", StringComparison.OrdinalIgnoreCase))
        {
            schemaRes.Errors.Should().NotBeEmpty(
                $"case '{caseName}' ({description}) is expected to fail JSON Schema validation");
            return;
        }

        var blockingRuleErrors = (rulesRes.Errors ?? [])
            .Where(e => e.Severity is RuleSeverity.Error or RuleSeverity.Critical)
            .ToList();

        blockingRuleErrors.Should().Contain(
            e => string.Equals(e.RuleId, expectedRuleId, StringComparison.OrdinalIgnoreCase),
            $"case '{caseName}' ({description}) expected rule '{expectedRuleId}', " +
            $"schemaErrors=[{string.Join("; ", (schemaRes.Errors ?? []).Select(s => $"{s.PropertyPath}:{s.Message}"))}], " +
            $"ruleErrors=[{string.Join("; ", blockingRuleErrors.Select(r => $"{r.RuleId}@{r.PropertyPath}:{r.Message}"))}]");
    }

    [Fact]
    public async Task SchemaVerificationService_Should_Run_NonCcd_Contract_With_ReferenceData_And_Valid_Fixture()
    {
        // Arrange
        var verifier = EdcTestDataLoader.CreateSchemaVerificationService();
        var yaml = EdcSurveyV1ContractBuilder.BuildNonCcdOdcsYaml();
        var refDataYaml = EdcSurveyV1ContractBuilder.NonCcdReferenceDataYaml;
        var validPayload = EdcSurveyV1PayloadBuilder.BuildCompletePayloadJson();

        // Relax code-pattern check to Warning for verification of draft contract containing oversized codes
        var policy = new SchemaValidationPolicy().WithAllowEmptyCatalogueTagWarnings();
        var groupProfile = new ContractGroupProfile
        {
            AnalyserProfile = new ContractAnalyserProfile
            {
                CheckSeverities =
                {
                    [EdcAnalyserCheckKeys.CodePatternMismatch] = AnalyserCheckSeverity.Warning
                }
            }
        };

        // Act
        var report = (await verifier.VerifyCandidateSchemaAsync(
            rawSchemaJson: yaml,
            rawRulesJson: null,
            sampleValidPayloads: [validPayload],
            sampleInvalidPayloads: [],
            identifierConfig: null,
            cancellationToken: CancellationToken.None,
            validationPolicy: policy,
            ambientFixtures: null,
            groupProfile: groupProfile,
            filePolicy: null,
            extras: new SchemaVerificationExtras(RawReferenceDataYaml: refDataYaml))).ShouldSucceed();

        // Assert
        report.Errors.Should().BeEmpty(
            "expected 0 errors when code-pattern check is downgraded to Warning, got: " +
            string.Join(" | ", report.Errors));
        report.IsSuccessful.Should().BeTrue();
        report.HasWarnings.Should().BeTrue("draft contract analyser findings surface as warnings");
    }
}
