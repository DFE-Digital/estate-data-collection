using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.UseCases.Schemas.VerifySchema;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Tests.Common.Fixtures;
using EstateDataCollection.Tests.Unit.TestHelpers;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.UseCases.Schemas;

public class VerifySchemaUseCaseTests
{
    private readonly ISchemaVerificationService _verifier = Substitute.For<ISchemaVerificationService>();
    private readonly VerifySchemaUseCase _sut;

    public VerifySchemaUseCaseTests()
    {
        _sut = new VerifySchemaUseCase(
            _verifier,
            new OdcsContractParser(),
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.VerifySchemaUseCase);
    }

    [Fact]
    public async Task When_Schema_Syntax_And_Test_Fixtures_Pass_It_Should_Return_Successful_Verification_With_EngineTraces()
    {
        // Arrange
        ValidationEngineTrace[] traces =
        [
            new(
                new WorkflowEngineDescriptor("json-schema", "JsonSchema.Net Validator", ValidationEngineKinds.StructuralSchema, "Validates structure"),
                SubmissionProcessOutcome.Succeeded,
                ItemsEvaluated: 3,
                ViolationCount: 0,
                DurationMs: 2,
                Summary: "Schema valid; checked 1 valid and 1 invalid fixture(s)")
        ];

        _verifier.VerifyCandidateSchemaAsync(
                JsonSchemaFixtures.ValidV1Schema,
                null,
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<SchemaIdentifierConfig?>(),
                Arg.Any<CancellationToken>(),
                Arg.Any<SchemaValidationPolicy?>(),
                Arg.Any<IReadOnlyDictionary<string, JsonNode?>?>(),
                Arg.Any<ContractGroupProfile?>())
            .Returns(Result<SchemaVerificationResult>.Success(new SchemaVerificationResult([], [], EngineTraces: traces)));

        var request = new VerifySchemaRequest(
            JsonSchemaFixtures.ValidV1Schema,
            [SurveyPayloadFixtures.ValidPayloadJson],
            [SurveyPayloadFixtures.MissingUrnJson]);

        // Act
        var result = await _sut.ExecuteAsync(request);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsSuccessful.Should().BeTrue();
        result.Value.EngineTraces.Should().NotBeNull().And.ContainSingle(t => t.Descriptor.EngineId == "json-schema");
    }

    [Fact]
    public async Task When_Schema_Contains_Syntax_Or_Fixture_Violations_It_Should_Return_Diagnostic_Report_With_IsSuccessful_False()
    {
        // Arrange
        _verifier.VerifyCandidateSchemaAsync(
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<SchemaIdentifierConfig?>(),
                Arg.Any<CancellationToken>(),
                Arg.Any<SchemaValidationPolicy?>(),
                Arg.Any<IReadOnlyDictionary<string, JsonNode?>?>(),
                Arg.Any<ContractGroupProfile?>())
            .Returns(Result<SchemaVerificationResult>.Success(new SchemaVerificationResult(
                ["Meta-schema violation: type must be string"],
                ["SampleValidFixtures[0] rejected by schema"])));

        var request = new VerifySchemaRequest(
            "{}",
            [],
            []);

        // Act
        var result = await _sut.ExecuteAsync(request);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsSuccessful.Should().BeFalse();
        result.Value.SyntaxErrors.Should().HaveCount(1);
        result.Value.FixtureErrors.Should().HaveCount(1);
        result.Value.Issues![RuleSeverity.Error].Should().HaveCount(2);
    }
}
