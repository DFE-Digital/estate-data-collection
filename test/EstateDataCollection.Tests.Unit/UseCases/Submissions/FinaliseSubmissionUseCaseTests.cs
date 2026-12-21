using System.Text.Json;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.UseCases.Submissions;
using EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Builders.Contracts;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Common.Fixtures;
using EstateDataCollection.Tests.Unit.TestHelpers;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.UseCases.Submissions;

public sealed class FinaliseSubmissionUseCaseTests
{
    private readonly ISubmissionInfrastructure _repository = Substitute.For<ISubmissionInfrastructure>();
    private readonly ISchemaRegistry _registry = Substitute.For<ISchemaRegistry>();
    private readonly ISchemaValidator _validator = Substitute.For<ISchemaValidator>();
    private readonly FinaliseSubmissionUseCase _sut;

    public FinaliseSubmissionUseCaseTests()
    {
        var validationService = TestValidationFactory.CreatePayloadValidationService(schemaValidator: _validator);
        var evaluationService = new SubmissionEvaluationService(
            _repository,
            _registry,
            validationService,
            TestValidationFactory.DefaultValidationOptions);
        _sut = new FinaliseSubmissionUseCase(
            _repository,
            evaluationService,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.FinaliseSubmissionUseCase,
            Substitute.For<IPipelineDispatcher>());
    }

    [Fact]
    public async Task When_Finalising_An_Incomplete_Or_Invalid_Payload_It_Should_Return_Validation_Error_And_Not_Promote()
    {
        // Arrange
        var session = new SubmissionSessionBuilder().Build();
        var resolved = new ResolvedSchemaBuilder().Build();

        _repository.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));
        _repository.GetDraftPayloadAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success(SurveyPayloadFixtures.MissingUrnJson));
        _registry.GetExplicitSchemaAsync("edc_payload", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolved));
        _validator.ValidateAsync(SurveyPayloadFixtures.MissingUrnJson, resolved.Schema, Arg.Any<CancellationToken>())
            .Returns(Result<SchemaValidationResult>.Success(new SchemaValidationResult(
            [
                new ValidationError("#/urn", "Required property 'urn' not found")
            ])));

        var request = new FinaliseSubmissionRequest(session.SubmissionId);

        // Act
        var result = await _sut.ExecuteAsync(request);

        // Assert
        result.ShouldFailWith("Schema.ContractViolation");
        await _repository.DidNotReceive().PromoteToProcessedAsync(
            Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task When_Finalising_A_Valid_Payload_It_Should_Promote_To_Processed_Container_And_Return_Success()
    {
        // Arrange
        var session = new SubmissionSessionBuilder().Build();
        var resolved = new ResolvedSchemaBuilder().Build();

        _repository.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));
        _repository.GetDraftPayloadAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success(SurveyPayloadFixtures.ValidPayloadJson));
        _registry.GetExplicitSchemaAsync("edc_payload", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolved));
        _validator.ValidateAsync(SurveyPayloadFixtures.ValidPayloadJson, resolved.Schema, Arg.Any<CancellationToken>())
            .Returns(Result<SchemaValidationResult>.Success(new SchemaValidationResult([])));
        _repository.PromoteToProcessedAsync(session.SubmissionId, "URN", "104521", "edc_payload", 1, Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("https://storage/processed/urn=104521/final.json"));

        var request = new FinaliseSubmissionRequest(session.SubmissionId);

        // Act
        var result = (await _sut.ExecuteAsync(request)).ShouldSucceed();

        // Assert
        result.Status.Key.Should().Be(SubmissionLifecycleState.Finalised);
        result.Identifier.Should().Be("104521");
        result.IdentifierType.Should().Be("URN");
        result.ProcessedBlobUri.Should().Contain("processed/urn=104521");
    }

    [Fact]
    public async Task Should_Extract_Nested_School_Urn_And_Enforce_Quality_Rules()
    {
        // Arrange
        var session = new SubmissionSessionBuilder().WithSchemaName("edc-school-site").Build();
        var schemaJson = EdcSchoolSiteContractBuilder.DefaultSchemaJson;
        var rules = JsonSerializer.Deserialize<List<BusinessRule>>(
            EdcSchoolSiteContractBuilder.DefaultRulesJson,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var resolved = new ResolvedSchemaBuilder()
            .ConfigureMetadata(m => m.WithName("edc-school-site").WithSchema(schemaJson))
            .WithSchemaJson(schemaJson)
            .WithRules(rules)
            .Build();

        _repository.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));
        _repository.GetDraftPayloadAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success(CdePayloadFixtures.ValidSchoolSitePayload));
        _repository.PromoteToProcessedAsync(session.SubmissionId, "URN", "123456", "edc-school-site", 1, Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("https://blob.local/processed/123456/edc-school-site/v1.json"));
        _registry.GetExplicitSchemaAsync("edc-school-site", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolved));

        var schemaValidator = TestValidationFactory.CreateJsonSchemaValidator();
        var validationService = TestValidationFactory.CreatePayloadValidationService(schemaValidator: schemaValidator);
        var evaluationService = new SubmissionEvaluationService(
            _repository,
            _registry,
            validationService,
            TestValidationFactory.DefaultValidationOptions);
        var sut = new FinaliseSubmissionUseCase(
            _repository,
            evaluationService,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.FinaliseSubmissionUseCase,
            Substitute.For<IPipelineDispatcher>());
        var request = new FinaliseSubmissionRequest(session.SubmissionId);

        // Act
        var result = (await sut.ExecuteAsync(request)).ShouldSucceed();

        // Assert
        result.Identifier.Should().Be("123456");
        result.IdentifierType.Should().Be("URN");
        await _repository.Received(1).PromoteToProcessedAsync(
            session.SubmissionId, "URN", "123456", "edc-school-site", 1, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task When_Finalise_Pipeline_Uses_Soft_ErrorPolicy_It_Should_Not_Reject_On_Validation_Errors()
    {
        // Arrange
        var session = new SubmissionSessionBuilder().Build();
        var resolved = new ResolvedSchemaBuilder().Build();

        _repository.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));
        _repository.GetDraftPayloadAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success(SurveyPayloadFixtures.ValidPayloadJson));
        _registry.GetExplicitSchemaAsync("edc_payload", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolved));
        _validator.ValidateAsync(SurveyPayloadFixtures.ValidPayloadJson, resolved.Schema, Arg.Any<CancellationToken>())
            .Returns(Result<SchemaValidationResult>.Success(new SchemaValidationResult(
            [
                new ValidationError("#/school_name", "Advisory soft-policy violation")
            ])));
        _repository.PromoteToProcessedAsync(session.SubmissionId, "URN", "104521", "edc_payload", 1, Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("https://storage/processed/urn=104521/final.json"));

        var softFinaliseDef = new WorkflowDefinition(
            Name: PipelineNames.SubmissionFinalise,
            Mode: WorkflowExecutionMode.Direct,
            Triggers: [WorkflowTriggerBinding.ForEvent<SubmissionFinaliseValidatingEvent>()],
            Steps:
            [
                new(WorkflowStepIds.JsonSchema),
                new(WorkflowStepIds.IdentifierExtraction)
            ],
            OperationKind: WorkflowOperationKind.SubmissionFinalise,
            ErrorPolicy: WorkflowErrorPolicy.Soft);

        var registry = TestValidationFactory.CreatePipelineRegistry([softFinaliseDef]);
        var runner = TestValidationFactory.CreateWorkflowRunner(
            _validator,
            TestValidationFactory.CreateQualityRuleCoordinator(),
            additionalDefinitions: [softFinaliseDef]);
        var dispatcher = TestValidationFactory.CreatePipelineDispatcher(runner, registry: registry);
        var validationService = TestValidationFactory.CreatePayloadValidationService(
            schemaValidator: _validator,
            pipelineDispatcher: dispatcher);
        var evaluationService = new SubmissionEvaluationService(
            _repository,
            _registry,
            validationService,
            TestValidationFactory.DefaultValidationOptions);
        var sut = new FinaliseSubmissionUseCase(
            _repository,
            evaluationService,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.FinaliseSubmissionUseCase,
            dispatcher);

        // Act
        var result = (await sut.ExecuteAsync(new FinaliseSubmissionRequest(session.SubmissionId))).ShouldSucceed();

        // Assert
        result.Status.Key.Should().Be(SubmissionLifecycleState.Finalised);
        result.Issues.Should().ContainKey(RuleSeverity.Error);
        await _repository.Received(1).PromoteToProcessedAsync(
            session.SubmissionId, "URN", "104521", "edc_payload", 1, Arg.Any<CancellationToken>());
    }
}
