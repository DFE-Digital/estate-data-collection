using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.UseCases.Schemas.VerifySchema;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Tests.Common.Builders.Contracts;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Common.Fixtures;
using EstateDataCollection.Tests.Unit.TestHelpers;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Validation;

public sealed class SchemaVerificationServiceTests
{
    private static SchemaVerificationService CreateService() =>
        TestValidationFactory.CreateSchemaVerificationService();

    [Fact]
    public async Task VerifyCandidateSchemaAsync_Should_Verify_Schema_And_Rules_Without_Blob_Storage()
    {
        // Arrange
        var sut = CreateService();
        var odcsYaml = EdcSchoolSiteContractBuilder.DefaultOdcsYaml;

        // Act
        var result = (await sut.VerifyCandidateSchemaAsync(
            rawSchemaJson: odcsYaml,
            rawRulesJson: null,
            sampleValidPayloads: [CdePayloadFixtures.ValidSchoolSitePayload],
            sampleInvalidPayloads: [CdePayloadFixtures.InvalidTimestampSchoolSitePayload])).ShouldSucceed();

        // Assert
        result.IsSuccessful.Should().BeTrue();
        result.SyntaxErrors.Should().BeEmpty();
        result.FixtureErrors.Should().BeEmpty();
        result.Warnings.Should().ContainSingle(w => w.Message.Contains("unknown if expected"));
        result.EngineTraces.Should().NotBeNull();
        result.EngineTraces!.Select(t => t.Descriptor.EngineId).Should().BeEquivalentTo(
            ["json-schema", "jsonlogic", "cel", "unique", "identifier-extractor", "contract-consistency-analyser"]);
        result.EngineTraces.Single(t => t.Descriptor.EngineId == "json-schema").Outcome.Key
            .Should().Be(SubmissionProcessOutcome.Succeeded);
        result.EngineTraces.Single(t => t.Descriptor.EngineId == "jsonlogic").Outcome.Key
            .Should().Be(SubmissionProcessOutcome.Succeeded);
        result.EngineTraces.Single(t => t.Descriptor.EngineId == "cel").Outcome.Key
            .Should().Be(SubmissionProcessOutcome.Skipped);
    }

    [Fact]
    public async Task VerifyCandidateSchemaAsync_When_Inputs_Empty_Should_Return_Syntax_Error()
    {
        // Arrange
        var sut = CreateService();

        // Act
        var result = (await sut.VerifyCandidateSchemaAsync(
            rawSchemaJson: null,
            rawRulesJson: null,
            sampleValidPayloads: [],
            sampleInvalidPayloads: [])).ShouldSucceed();

        // Assert
        result.IsSuccessful.Should().BeFalse();
        result.SyntaxErrors.Should().ContainSingle(e => e.Identifier == "schema");
    }

    [Fact]
    public async Task VerifyCandidateSchemaAsync_When_Cel_ValidFixture_Fails_Should_Isolate_Per_Engine_Diagnostics()
    {
        // Arrange
        var sut = CreateService();
        const string schemaJson = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "required": ["urn", "capacity"],
          "properties": {
            "urn": { "type": "integer" },
            "capacity": { "type": "integer" }
          }
        }
        """;
        const string rulesJson = """
        [
          {
            "id": "RULE-CAPACITY-CEL",
            "description": "Capacity >= 10",
            "severity": "ERROR",
            "engine": "cel",
            "path": "/",
            "message": "Capacity must be at least 10.",
            "assert": "this.capacity >= 10"
          }
        ]
        """;

        // Act
        var result = (await sut.VerifyCandidateSchemaAsync(
            rawSchemaJson: schemaJson,
            rawRulesJson: rulesJson,
            sampleValidPayloads: ["""{"urn":123456,"capacity":5}"""],
            sampleInvalidPayloads: [],
            identifierConfig: new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn" })).ShouldSucceed();

        // Assert
        result.IsSuccessful.Should().BeFalse();
        result.EngineTraces.Should().NotBeNull();
        result.EngineTraces!.Single(t => t.Descriptor.EngineId == "json-schema").Outcome.Key
            .Should().Be(SubmissionProcessOutcome.Succeeded);
        result.EngineTraces.Single(t => t.Descriptor.EngineId == "jsonlogic").Outcome.Key
            .Should().Be(SubmissionProcessOutcome.Skipped);

        var celFailTrace = result.EngineTraces.Single(t => t.Descriptor.EngineId == "cel");
        celFailTrace.Outcome.Key.Should().Be(SubmissionProcessOutcome.ValidationErrorsFound);
        celFailTrace.ViolationCount.Should().Be(1);
    }

    [Fact]
    public async Task VerifyCandidateSchemaAsync_When_Schema_Is_Malformed_Should_Mark_JsonSchema_Trace_Failed()
    {
        // Arrange
        var sut = CreateService();

        // Act
        var result = (await sut.VerifyCandidateSchemaAsync(
            rawSchemaJson: "{broken",
            rawRulesJson: null,
            sampleValidPayloads: [],
            sampleInvalidPayloads: [])).ShouldSucceed();

        // Assert
        result.IsSuccessful.Should().BeFalse();
        var schemaFailTrace = result.EngineTraces!.Single(t => t.Descriptor.EngineId == "json-schema");
        schemaFailTrace.Outcome.Key.Should().Be(SubmissionProcessOutcome.Failed);
        schemaFailTrace.ViolationCount.Should().Be(1);
    }

    [Fact]
    public async Task VerifyCandidateSchemaAsync_When_Workflow_Pipeline_Fails_Should_Surface_Fixture_Error_Not_Pass()
    {
        // Arrange
        const string schemaJson = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "required": ["urn"],
          "properties": { "urn": { "type": "string" } }
        }
        """;

        var dispatcher = Substitute.For<IPipelineDispatcher>();
        dispatcher.GetRegisteredEngineDescriptors().Returns([]);
        dispatcher.RunDirectForEventAsync(Arg.Any<IEvent>(), Arg.Any<PipelineRunInput>(), Arg.Any<CancellationToken>())
            .Returns(Result<PayloadValidationReport>.Failure(
                Error.Failure(ErrorCodes.StorageReadFailed, new { pipelineName = "schema-verify" })));

        var sut = TestValidationFactory.CreateSchemaVerificationService(
            pipelineDispatcher: dispatcher);

        // Act
        var result = (await sut.VerifyCandidateSchemaAsync(
            rawSchemaJson: schemaJson,
            rawRulesJson: null,
            sampleValidPayloads: ["""{"urn":"123456"}"""],
            sampleInvalidPayloads: [])).ShouldSucceed();

        // Assert — a failed pipeline must never let the valid fixture silently pass.
        result.IsSuccessful.Should().BeFalse();
        result.FixtureErrors.Should().ContainSingle(e =>
            e.Message.Contains("workflow execution failed", StringComparison.OrdinalIgnoreCase));
        result.FixtureErrors.Single().Metadata!["errorCode"].Should()
            .Be(ErrorCodes.StorageReadFailed.GetName());
    }

    [Fact]
    public async Task VerifySchemaUseCase_Should_Delegate_To_SchemaVerificationService()
    {
        // Arrange
        var verifier = Substitute.For<ISchemaVerificationService>();
        verifier.VerifyCandidateSchemaAsync(
                JsonSchemaFixtures.ValidV1Schema,
                null,
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<IReadOnlyList<string>>(),
                Arg.Any<SchemaIdentifierConfig?>(),
                Arg.Any<CancellationToken>(),
                Arg.Any<SchemaValidationPolicy?>(),
                Arg.Any<IReadOnlyDictionary<string, JsonNode?>?>(),
                Arg.Any<ContractGroupProfile?>())
            .Returns(Result<SchemaVerificationResult>.Success(new SchemaVerificationResult([], [])));

        var useCase = new VerifySchemaUseCase(
            verifier,
            new OdcsContractParser(),
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.VerifySchemaUseCase);
        var request = new VerifySchemaRequest(
            JsonSchemaFixtures.ValidV1Schema,
            [SurveyPayloadFixtures.ValidPayloadJson],
            [SurveyPayloadFixtures.MissingUrnJson]);

        // Act
        var result = await useCase.ExecuteAsync(request);

        // Assert
        result.IsSuccess.Should().BeTrue();
        await verifier.Received(1).VerifyCandidateSchemaAsync(
            JsonSchemaFixtures.ValidV1Schema,
            null,
            Arg.Is<IReadOnlyList<string>>(v => v.Count == 1),
            Arg.Is<IReadOnlyList<string>>(i => i.Count == 1),
            null,
            Arg.Any<CancellationToken>(),
            Arg.Any<SchemaValidationPolicy?>(),
            Arg.Any<IReadOnlyDictionary<string, JsonNode?>?>(),
            Arg.Any<ContractGroupProfile?>());
    }
}
