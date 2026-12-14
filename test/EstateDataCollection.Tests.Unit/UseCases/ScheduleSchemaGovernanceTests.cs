using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Models;
using EstateDataCollection.Application.Models.Contracts;
using EstateDataCollection.Application.UseCases.Schema.ScheduleSchema;
using EstateDataCollection.Application.Validators;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.UseCases;

public sealed class ScheduleSchemaGovernanceTests
{
    private const string SchemaWithoutUrnJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["score"],
      "properties": {
        "score": { "type": "number" }
      }
    }
    """;

    [Fact]
    public async Task Activate_Without_EffectiveDate_And_With_Active_Previous_Version_Should_Return_409_ConfirmationPrompt()
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var activeV1 = new SchemaMetadataBuilder()
            .WithName("school-return")
            .WithVersion(1)
            .WithSemanticVersion("1.0.0")
            .WithEffectiveFrom(DateTimeOffset.UtcNow.AddDays(-10))
            .Build();
        var candidateV2 = new ResolvedSchemaBuilder()
            .ConfigureMetadata(m => m
                .WithName("school-return")
                .WithVersion(2)
                .WithSemanticVersion("1.1.0")
                .Unscheduled())
            .Build();

        registry.GetExplicitSchemaAsync("school-return", 2, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(candidateV2));
        registry.ListSchemasAsync("school-return", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([activeV1, candidateV2.Metadata]));

        var sut = new ScheduleSchemaUseCase(
            registry,
            new SchemaUpdatePolicyEvaluator(),
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions);

        // Act
        var result = await sut.ExecuteAsync(
            new ScheduleSchemaRequest("school-return", 2, LifecycleAction: SchemaLifecycleAction.Activate),
            CancellationToken.None);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Conflict);
        result.Error.Code.Should().Be(ErrorCodes.SchemaActivationRequiresConfirmation.GetName());

        var prompt = result.Error.Details.Should().BeOfType<SchemaActivationConfirmationPrompt>().Subject;
        prompt.SchemaName.Should().Be("school-return");
        prompt.TargetVersion.Should().Be(2);
        prompt.MissingEffectiveDateWarning.Should().BeTrue();
        prompt.HasActiveVersionConflict.Should().BeTrue();
        prompt.ActiveVersions.Should().ContainSingle(v => v.Version == 1 && v.SemanticVersion == "1.0.0");
        prompt.AllowedResolutions.Select(r => r.Key).Should().Contain(
        [
            ActiveVersionConflictResolution.RetirePreviousImmediately,
            ActiveVersionConflictResolution.DeprecatePrevious,
            ActiveVersionConflictResolution.RunInParallel,
            ActiveVersionConflictResolution.ScheduleInstead
        ]);

        await registry.DidNotReceive().UpdateSchemaMetadataAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Confirming_MissingEffectiveDate_Without_Active_Conflict_Should_Activate_Schema()
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var candidateV1 = new ResolvedSchemaBuilder()
            .ConfigureMetadata(m => m.WithName("new-survey").WithVersion(1).WithSemanticVersion("1.0.0").Unscheduled())
            .Build();

        registry.GetExplicitSchemaAsync("new-survey", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(candidateV1));
        registry.ListSchemasAsync("new-survey", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([candidateV1.Metadata]));
        registry.UpdateSchemaMetadataAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var sut = new ScheduleSchemaUseCase(
            registry,
            new SchemaUpdatePolicyEvaluator(),
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions);

        // Act
        var result = (await sut.ExecuteAsync(
            new ScheduleSchemaRequest(
                "new-survey",
                1,
                LifecycleAction: SchemaLifecycleAction.Activate,
                ConfirmMissingEffectiveDate: true),
            CancellationToken.None)).ShouldSucceed();

        // Assert
        result.State.Key.Should().Be(SchemaLifecycleState.Active);
        result.EffectiveFromUtc.Should().NotBeNull();
        await registry.Received(1).UpdateSchemaMetadataAsync(
            Arg.Is<SchemaMetadata>(m => m.Version == 1 && m.State == SchemaLifecycleState.Active),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(ActiveVersionConflictResolution.RetirePreviousImmediately, SchemaLifecycleState.Retired)]
    [InlineData(ActiveVersionConflictResolution.DeprecatePrevious, SchemaLifecycleState.Deprecated)]
    [InlineData(ActiveVersionConflictResolution.RunInParallel, SchemaLifecycleState.Active)]
    public async Task ConflictResolution_Should_Apply_Requested_Transition_To_Previous_Active_Version(
        ActiveVersionConflictResolution resolution,
        SchemaLifecycleState expectedPreviousState)
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var activeV1 = new SchemaMetadataBuilder()
            .WithName("school-return")
            .WithVersion(1)
            .WithSemanticVersion("1.0.0")
            .WithEffectiveFrom(DateTimeOffset.UtcNow.AddDays(-5))
            .Build();
        var candidateV2 = new ResolvedSchemaBuilder()
            .ConfigureMetadata(m => m.WithName("school-return").WithVersion(2).WithSemanticVersion("1.1.0").Unscheduled())
            .Build();

        registry.GetExplicitSchemaAsync("school-return", 2, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(candidateV2));
        registry.ListSchemasAsync("school-return", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([activeV1, candidateV2.Metadata]));
        registry.UpdateSchemaMetadataAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var sut = new ScheduleSchemaUseCase(
            registry,
            new SchemaUpdatePolicyEvaluator(),
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions);

        // Act
        var result = (await sut.ExecuteAsync(
            new ScheduleSchemaRequest(
                "school-return",
                2,
                LifecycleAction: SchemaLifecycleAction.Activate,
                ConflictResolution: resolution,
                ConfirmMissingEffectiveDate: true),
            CancellationToken.None)).ShouldSucceed();

        // Assert
        result.State.Key.Should().Be(SchemaLifecycleState.Active);
        activeV1.State.Should().Be(expectedPreviousState);

        var expectedUpdateCalls = resolution == ActiveVersionConflictResolution.RunInParallel ? 1 : 2;
        await registry.Received(expectedUpdateCalls).UpdateSchemaMetadataAsync(
            Arg.Any<SchemaMetadata>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConflictResolution_ScheduleInstead_Should_Require_Future_Date_And_Leave_Active_V1_Untouched()
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var activeV1 = new SchemaMetadataBuilder()
            .WithName("school-return")
            .WithVersion(1)
            .WithEffectiveFrom(DateTimeOffset.UtcNow.AddDays(-3))
            .Build();
        var candidateV2 = new ResolvedSchemaBuilder()
            .ConfigureMetadata(m => m.WithName("school-return").WithVersion(2).Unscheduled())
            .Build();

        registry.GetExplicitSchemaAsync("school-return", 2, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(candidateV2));
        registry.ListSchemasAsync("school-return", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([activeV1, candidateV2.Metadata]));
        registry.UpdateSchemaMetadataAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var sut = new ScheduleSchemaUseCase(
            registry,
            new SchemaUpdatePolicyEvaluator(),
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions);

        // Act 1: missing future date -> confirmation required
        var missingFuture = await sut.ExecuteAsync(
            new ScheduleSchemaRequest(
                "school-return",
                2,
                LifecycleAction: SchemaLifecycleAction.Activate,
                ConflictResolution: ActiveVersionConflictResolution.ScheduleInstead),
            CancellationToken.None);

        missingFuture.IsFailure.Should().BeTrue();
        missingFuture.Error.Code.Should().Be(ErrorCodes.SchemaActivationRequiresConfirmation.GetName());

        // Act 2: future date supplied -> Scheduled, v1 untouched
        var futureFrom = DateTimeOffset.UtcNow.AddDays(14);
        var scheduled = (await sut.ExecuteAsync(
            new ScheduleSchemaRequest(
                "school-return",
                2,
                EffectiveFromUtc: futureFrom,
                LifecycleAction: SchemaLifecycleAction.Schedule,
                ConflictResolution: ActiveVersionConflictResolution.ScheduleInstead),
            CancellationToken.None)).ShouldSucceed();

        scheduled.State.Key.Should().Be(SchemaLifecycleState.Scheduled);
        scheduled.EffectiveFromUtc.Should().Be(futureFrom);
        activeV1.State.Should().Be(SchemaLifecycleState.Active);
    }

    [Fact]
    public async Task InternalContractGroup_QaResults_Should_Skip_IdentifierAlignment_Requirement_During_Activation()
    {
        // Arrange
        var registry = Substitute.For<ISchemaRegistry>();
        var qaResultsSchema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SchemaWithoutUrnJson)
            .ConfigureMetadata(m => m
                .WithName("qa-summary")
                .WithVersion(1)
                .WithGroup(ContractGroupNames.QaResults)
                .WithSemanticVersion("1.0.0")
                .WithSchema(SchemaWithoutUrnJson)
                .Unscheduled())
            .Build();

        registry.GetExplicitSchemaAsync("qa-summary", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(qaResultsSchema));
        registry.ListSchemasAsync("qa-summary", Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SchemaMetadata>>.Success([qaResultsSchema.Metadata]));
        registry.UpdateSchemaMetadataAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var sut = new ScheduleSchemaUseCase(
            registry,
            new SchemaUpdatePolicyEvaluator(),
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions);

        // Act: qa-results uses DefaultToImmediateUtcNow and IdentifierAlignment = Off
        var result = (await sut.ExecuteAsync(
            new ScheduleSchemaRequest("qa-summary", 1, LifecycleAction: SchemaLifecycleAction.Activate),
            CancellationToken.None)).ShouldSucceed();

        // Assert
        result.State.Key.Should().Be(SchemaLifecycleState.Active);
    }
}
