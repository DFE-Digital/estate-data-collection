using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.UseCases.Submissions;
using EstateDataCollection.Application.UseCases.Submissions.CreateSubmission;
using EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.UseCases.Submissions;

public sealed class InFlightSubmissionPinningTests
{
    private const string SimpleUrnSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["urn"],
      "properties": {
        "urn": { "type": "string" }
      }
    }
    """;

    [Theory]
    [InlineData(InFlightPinningStrategy.ExactVersion, "1.2.0")]
    [InlineData(InFlightPinningStrategy.FloatPatch, "1.2.*")]
    [InlineData(InFlightPinningStrategy.FloatMinor, "1.*")]
    [InlineData(InFlightPinningStrategy.FloatLatestActive, "*")]
    public async Task CreateSubmissionUseCase_Should_Stamp_Group_InitialSemVer_And_PinPattern(
        InFlightPinningStrategy strategy,
        string expectedPattern)
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var infrastructure = Substitute.For<ISubmissionInfrastructure>();

        var schemaV1 = BuildActiveSchema("school-return", 1, ContractGroupNames.Submission, "1.2.0");
        registry.ResolveActiveSchemaAsync("school-return", Arg.Any<DateTimeOffset>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(schemaV1));

        SubmissionSession? capturedSession = null;
        infrastructure.CreateSessionAsync(Arg.Do<SubmissionSession>(s => capturedSession = s), Arg.Any<CancellationToken>())
            .Returns(call => Result<Guid>.Success(call.ArgAt<SubmissionSession>(0).SubmissionId));

        var groupOptions = CreateGroupOptions(ContractGroupNames.Submission, strategy);
        var sut = new CreateSubmissionUseCase(
            registry,
            infrastructure,
            contractGroupOptions: groupOptions,
            instrumentation: TestInstrumentation.CreateSubmissionUseCase);

        // Act
        (await sut.ExecuteAsync(new CreateSubmissionRequest("school-return", null), CancellationToken.None)).ShouldSucceed();

        // Assert
        capturedSession.Should().NotBeNull();
        capturedSession!.SchemaGroup.Should().Be(ContractGroupNames.Submission);
        capturedSession.InitialSemanticVersion.Should().Be("1.2.0");
        capturedSession.PinnedVersionPattern.Should().Be(expectedPattern);
        capturedSession.EffectiveSchemaVersion.Should().Be(1);
    }

    [Theory]
    [InlineData("1.2.0", 1, "1.2.0")]
    [InlineData("1.2.*", 2, "1.2.1")]
    [InlineData("1.*", 3, "1.3.0")]
    [InlineData("*", 4, "2.0.0")]
    public async Task ResolveSchemaForSessionAsync_Should_Select_Highest_Active_Matching_Version_In_Same_Group(
        string pinPattern,
        int expectedResolvedVersion,
        string expectedResolvedSemVer)
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var infrastructure = Substitute.For<ISubmissionInfrastructure>();
        var validator = Substitute.For<IPayloadValidationService>();

        var v1 = BuildActiveSchema("school-return", 1, ContractGroupNames.Submission, "1.2.0");
        var v2 = BuildActiveSchema("school-return", 2, ContractGroupNames.Submission, "1.2.1");
        var v3 = BuildActiveSchema("school-return", 3, ContractGroupNames.Submission, "1.3.0");
        var v4 = BuildActiveSchema("school-return", 4, ContractGroupNames.Submission, "2.0.0");
        var otherGroupV5 = BuildActiveSchema("school-return", 5, TestContractGroups.InternalRapid, "9.0.0");

        var allMetadata = new[] { v1.Metadata, v2.Metadata, v3.Metadata, v4.Metadata, otherGroupV5.Metadata };
        var byVersion = new Dictionary<int, ResolvedSchema>
        {
            [1] = v1,
            [2] = v2,
            [3] = v3,
            [4] = v4,
            [5] = otherGroupV5
        };

        registry.ListSchemasAsync("school-return", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success(allMetadata));
        registry.GetExplicitSchemaAsync("school-return", Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => Result<ResolvedSchema>.Success(byVersion[call.ArgAt<int>(1)]));

        var session = SubmissionSession.Create(
            "school-return",
            schemaVersion: 1,
            schemaGroup: ContractGroupNames.Submission,
            initialSemanticVersion: "1.2.0",
            pinnedVersionPattern: pinPattern);

        var evaluationService = new SubmissionEvaluationService(
            infrastructure,
            registry,
            validator,
            TestValidationFactory.DefaultValidationOptions);

        // Act
        var resolved = (await evaluationService.ResolveSchemaForSessionAsync(session, CancellationToken.None)).ShouldSucceed();

        // Assert
        resolved.Metadata.Version.Should().Be(expectedResolvedVersion);
        resolved.Metadata.SemanticVersion.Should().Be(expectedResolvedSemVer);
        session.ResolvedSchemaVersion.Should().Be(expectedResolvedVersion);
        session.ResolvedSemanticVersion.Should().Be(expectedResolvedSemVer);
        session.EffectiveSchemaVersion.Should().Be(expectedResolvedVersion);
    }

    [Fact]
    public async Task Update_And_Finalise_With_FloatPatch_Should_Evaluate_Against_Upgraded_Patch_And_Stamp_Resolved_SemVer_On_Promotion()
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var infrastructure = Substitute.For<ISubmissionInfrastructure>();
        var indexRepo = Substitute.For<IIdentifierIndexRepository>();
        var payloadValidator = TestValidationFactory.CreatePayloadValidationService();

        var v1 = BuildActiveSchema("qa-ingest-form", 1, TestContractGroups.InternalGoverned, "1.2.0");
        var v2 = BuildActiveSchema("qa-ingest-form", 2, TestContractGroups.InternalGoverned, "1.2.1");
        var v3 = BuildActiveSchema("qa-ingest-form", 3, TestContractGroups.InternalGoverned, "1.3.0");

        registry.ListSchemasAsync("qa-ingest-form", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([v1.Metadata, v2.Metadata, v3.Metadata]));
        registry.GetExplicitSchemaAsync("qa-ingest-form", 2, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(v2));

        var session = SubmissionSession.Create(
            "qa-ingest-form",
            schemaVersion: 1,
            schemaGroup: TestContractGroups.InternalGoverned,
            initialSemanticVersion: "1.2.0",
            pinnedVersionPattern: "1.2.*");

        const string validPayload = """{"urn":"104521"}""";
        infrastructure.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));
        infrastructure.GetDraftItemsAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(
                Result<IReadOnlyList<SubmissionDraftItem>>.Success([]),
                Result<IReadOnlyList<SubmissionDraftItem>>.Success([new SubmissionDraftItem("draft-1.json", DateTimeOffset.UtcNow, validPayload, validPayload.Length)]));
        infrastructure.SaveDraftPayloadAsync(session.SubmissionId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        infrastructure.PromoteToProcessedAsync(
                session.SubmissionId,
                "URN",
                "104521",
                "qa-ingest-form",
                2,
                false,
                "1.2.1",
                Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("https://storage.local/processed/qa-ingest-form/v2/submission.json"));

        var evaluationService = new SubmissionEvaluationService(
            infrastructure,
            registry,
            payloadValidator,
            TestValidationFactory.DefaultValidationOptions);
        var updateUseCase = new UpdateSubmissionUseCase(
            infrastructure,
            evaluationService,
            indexRepo,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.UpdateSubmissionUseCase);
        var finaliseUseCase = new FinaliseSubmissionUseCase(
            infrastructure,
            evaluationService,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.FinaliseSubmissionUseCase,
            Substitute.For<IPipelineDispatcher>());

        // Act
        (await updateUseCase.ExecuteAsync(new UpdateSubmissionRequest(session.SubmissionId, validPayload), CancellationToken.None))
            .ShouldSucceed();
        var finaliseResult = (await finaliseUseCase.ExecuteAsync(new FinaliseSubmissionRequest(session.SubmissionId), CancellationToken.None))
            .ShouldSucceed();

        // Assert
        finaliseResult.SchemaVersion.Should().Be(2);
        session.ResolvedSchemaVersion.Should().Be(2);
        session.ResolvedSemanticVersion.Should().Be("1.2.1");

        await infrastructure.Received(1).PromoteToProcessedAsync(
            session.SubmissionId,
            "URN",
            "104521",
            "qa-ingest-form",
            2,
            false,
            "1.2.1",
            Arg.Any<CancellationToken>());
    }

    private static ResolvedSchema BuildActiveSchema(string name, int version, string group, string semVer)
    {
        return new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleUrnSchemaJson)
            .ConfigureMetadata(m => m
                .WithName(name)
                .WithVersion(version)
                .WithGroup(group)
                .WithSemanticVersion(semVer)
                .WithSchema(SimpleUrnSchemaJson)
                .WithUrnPointer("/urn", required: true)
                .WithEffectiveFrom(DateTimeOffset.UtcNow.AddDays(-1)))
            .Build();
    }

    private static IOptions<ContractGroupOptions> CreateGroupOptions(string groupName, InFlightPinningStrategy strategy)
    {
        var profile = ContractGroupProfile.CreateSubmissionDefault();
        profile.Name = groupName;
        profile.UpdatePolicy.InFlightPinning = strategy;

        var options = new ContractGroupOptions
        {
            Groups = new Dictionary<string, ContractGroupProfile>(StringComparer.OrdinalIgnoreCase)
            {
                [groupName] = profile
            }
        };

        return Options.Create(options);
    }
}
