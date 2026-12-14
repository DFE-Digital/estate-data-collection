using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.UseCases.Submissions;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Fixtures;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Json.Schema;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.UseCases.Submissions;

public class UpdateSubmissionUseCaseTests
{
    private readonly ISubmissionInfrastructure _infrastructure = Substitute.For<ISubmissionInfrastructure>();
    private readonly ISchemaRegistry _registry = Substitute.For<ISchemaRegistry>();
    private readonly ISchemaValidator _validator = Substitute.For<ISchemaValidator>();
    private readonly UpdateSubmissionUseCase _sut;

    public UpdateSubmissionUseCaseTests()
    {
        var draftValidationOptions = new ValidationOptions { ValidateIdentifierOnDraftUpdate = false };
        var draftOptions = Options.Create(draftValidationOptions);
        var validationService = TestValidationFactory.CreatePayloadValidationService(
            schemaValidator: _validator,
            logicValidator: TestValidationFactory.CreateQualityRuleCoordinator(),
            options: draftValidationOptions);
        var evaluationService = new SubmissionEvaluationService(_infrastructure, _registry, validationService, draftOptions);
        _sut = new UpdateSubmissionUseCase(
            _infrastructure,
            evaluationService,
            NullIdentifierIndexRepository.Instance,
            draftOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.UpdateSubmissionUseCase);
    }

    [Fact]
    public async Task When_Session_Id_Does_Not_Exist_It_Should_Return_Not_Found()
    {
        // Arrange
        var submissionId = Guid.NewGuid();
        _infrastructure.GetSessionAsync(submissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Failure(Error.NotFound(ErrorCodes.SubmissionNotFound)));

        var request = new UpdateSubmissionRequest(submissionId, SurveyPayloadFixtures.ValidPayloadJson);

        // Act
        var result = await _sut.ExecuteAsync(request);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Submission.NotFound");
    }

    [Fact]
    public async Task When_Session_Is_Already_Finalised_It_Should_Reject_Modifications_With_Forbidden()
    {
        // Arrange
        var submissionId = Guid.NewGuid();
        var session = SubmissionSession.Create("edc_payload", 1);
        session.Finalise();

        _infrastructure.GetSessionAsync(submissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var request = new UpdateSubmissionRequest(submissionId, SurveyPayloadFixtures.ValidPayloadJson);

        // Act
        var result = await _sut.ExecuteAsync(request);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Submission.AlreadyFinalised");

        await _infrastructure.DidNotReceive().SaveDraftPayloadAsync(
            Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task When_Draft_Payload_Is_Incomplete_It_Should_Still_Persist_Draft_And_Return_Pending_Errors()
    {
        // Arrange
        var submissionId = Guid.NewGuid();
        var session = SubmissionSession.Create("edc_payload", 1);

        _infrastructure.GetSessionAsync(submissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var schemaMetadata = new SchemaMetadataBuilder().Build();
        var compiledSchema = JsonSchema.FromText(JsonSchemaFixtures.ValidV1Schema);

        _registry.GetExplicitSchemaAsync("edc_payload", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(new ResolvedSchema(schemaMetadata, compiledSchema)));

        List<ValidationError> pendingErrors =
        [
            new("#/school_address", "Required property 'school_address' not found")
        ];

        _validator.ValidateAsync(SurveyPayloadFixtures.MissingUrnJson, compiledSchema, Arg.Any<CancellationToken>())
            .Returns(Result<SchemaValidationResult>.Success(new SchemaValidationResult(pendingErrors)));

        _infrastructure.SaveDraftPayloadAsync(submissionId, SurveyPayloadFixtures.MissingUrnJson, Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var request = new UpdateSubmissionRequest(submissionId, SurveyPayloadFixtures.MissingUrnJson);

        // Act
        var result = await _sut.ExecuteAsync(request);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsSuccessful.Should().BeFalse();
        result.Value.PendingErrors.Should().HaveCount(1);
        result.Value.PendingErrors[0].PropertyPath.Should().Be("#/school_address");

        await _infrastructure.Received(1).SaveDraftPayloadAsync(
            submissionId, SurveyPayloadFixtures.MissingUrnJson, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task When_Draft_Payload_Has_Missing_Or_Invalid_Custom_Identifier_With_ValidationService_Should_Include_In_PendingErrors_And_Deduplicate()
    {
        // Arrange
        const string laestabSchema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "required": ["establishment"],
          "properties": {
            "establishment": {
              "type": "object",
              "required": ["laestab"],
              "properties": { "laestab": { "type": "string" } }
            }
          }
        }
        """;

        var submissionId = Guid.NewGuid();
        var session = SubmissionSession.Create("edc-laestab", 1);

        _infrastructure.GetSessionAsync(submissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var resolved = new ResolvedSchemaBuilder()
            .ConfigureMetadata(m => m
                .WithName("edc-laestab")
                .WithSchema(laestabSchema)
                .WithIdentifierConfig(new SchemaIdentifierConfig { Type = "LAEstab", JsonPointer = "/establishment/laestab", Required = true }))
            .WithSchemaJson(laestabSchema)
            .Build();

        _registry.GetExplicitSchemaAsync("edc-laestab", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolved));

        const string invalidUnsafePayload = """{"establishment":{"laestab":"201/3614"}}""";
        _infrastructure.SaveDraftPayloadAsync(submissionId, invalidUnsafePayload, Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var validationService = TestValidationFactory.CreatePayloadValidationService(
            schemaValidator: TestValidationFactory.CreateJsonSchemaValidator(),
            logicValidator: TestValidationFactory.CreateQualityRuleCoordinator());
        var evaluationService = new SubmissionEvaluationService(
            _infrastructure,
            _registry,
            validationService,
            TestValidationFactory.DefaultValidationOptions);
        var sut = new UpdateSubmissionUseCase(
            _infrastructure,
            evaluationService,
            NullIdentifierIndexRepository.Instance,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.UpdateSubmissionUseCase);
        var request = new UpdateSubmissionRequest(submissionId, invalidUnsafePayload);

        // Act
        var result = await sut.ExecuteAsync(request);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsSuccessful.Should().BeFalse();
        result.Value.PendingErrors.Should().ContainSingle(e =>
            e.PropertyPath == "#/establishment/laestab" &&
            e.Message.Contains("LAEstab"));
    }

    [Fact]
    public async Task When_Draft_Payload_Is_Complete_And_Valid_It_Should_Persist_Draft_With_No_Pending_Errors()
    {
        // Arrange
        var submissionId = Guid.NewGuid();
        var session = SubmissionSession.Create("edc_payload", 1);

        _infrastructure.GetSessionAsync(submissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var schemaMetadata = new SchemaMetadataBuilder().Build();
        var compiledSchema = JsonSchema.FromText(JsonSchemaFixtures.ValidV1Schema);

        _registry.GetExplicitSchemaAsync("edc_payload", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(new ResolvedSchema(schemaMetadata, compiledSchema)));

        _validator.ValidateAsync(SurveyPayloadFixtures.ValidPayloadJson, compiledSchema, Arg.Any<CancellationToken>())
            .Returns(Result<SchemaValidationResult>.Success(new SchemaValidationResult([])));

        _infrastructure.SaveDraftPayloadAsync(submissionId, SurveyPayloadFixtures.ValidPayloadJson, Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var request = new UpdateSubmissionRequest(submissionId, SurveyPayloadFixtures.ValidPayloadJson);

        // Act
        var result = await _sut.ExecuteAsync(request);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsSuccessful.Should().BeTrue();
        result.Value.PendingErrors.Should().BeEmpty();
    }
}
