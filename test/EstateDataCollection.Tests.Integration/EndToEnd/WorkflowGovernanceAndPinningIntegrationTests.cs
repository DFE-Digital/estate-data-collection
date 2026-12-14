using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.UseCases.Schemas.ScheduleSchema;
using EstateDataCollection.Application.UseCases.Schemas.VerifySchema;
using EstateDataCollection.Application.UseCases.Submissions.CreateSubmission;
using EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissionStatus;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.AzureFunctions.Admin.Models.Dtos;
using EstateDataCollection.AzureFunctions.Admin.Routes.Api;
using EstateDataCollection.AzureFunctions.Public.Routes;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Common.Fixtures;
using EstateDataCollection.Tests.Integration.Builders;
using EstateDataCollection.Tests.Integration.Extensions;
using EstateDataCollection.Tests.Integration.Fixtures;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace EstateDataCollection.Tests.Integration.EndToEnd;

[Collection("AzuriteCollection")]
public sealed class WorkflowGovernanceAndPinningIntegrationTests(AzuriteFixture fixture)
    : IDisposable
{
    private const string PinningV1SchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["urn"],
      "properties": {
        "urn": { "type": "string" },
        "siteCode": { "type": "string" }
      }
    }
    """;

    private const string PinningV2PatchSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["urn", "siteCode"],
      "properties": {
        "urn": { "type": "string" },
        "siteCode": { "type": "string", "minLength": 3 }
      }
    }
    """;

    private const string NoUrnQaIngestSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["check_code", "metric_value"],
      "properties": {
        "check_code": { "type": "string" },
        "metric_value": { "type": "integer" }
      }
    }
    """;

    private readonly IntegrationEndpointHarness _harness = new(fixture);

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task InFlightPinning_FloatPatch_Should_Evaluate_Report_And_Record_Floated_V2_EndToEnd()
    {
        // Arrange
        using var floatPatchHarness = new IntegrationEndpointHarness(
            fixture,
            configurationOverrides: new Dictionary<string, string?>
            {
                ["ContractGroups:Groups:submission:UpdatePolicy:InFlightPinning"] = nameof(InFlightPinningStrategy.FloatPatch)
            });

        var schemaName = IntegrationEndpointHarness.UniqueName("pin_e2e");
        var submitEndpoint = floatPatchHarness.Get<PostSubmitSchemaEndpoint>();
        var scheduleEndpoint = floatPatchHarness.Get<PatchScheduleSchemaEndpoint>();
        var createEndpoint = floatPatchHarness.Get<PostCreateSubmissionEndpoint>();
        var updateEndpoint = floatPatchHarness.Get<PutUpdateSubmissionEndpoint>();
        var statusEndpoint = floatPatchHarness.Get<GetSubmissionStatusEndpoint>();
        var finaliseEndpoint = floatPatchHarness.Get<PostFinaliseSubmissionEndpoint>();

        var urnIdentifier = new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true };

        // 1. Submit & activate v1 (1.0.0)
        (await submitEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new SubmitSchemaBodyDto(
                    SchemaJson: PinningV1SchemaJson,
                    IdentifierConfig: urnIdentifier,
                    SemanticVersion: "1.0.0")),
                schemaName, 1, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status201Created);

        (await scheduleEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new ScheduleSchemaBodyDto(
                    EffectiveFromUtc: DateTimeOffset.UtcNow.AddMinutes(-10),
                    LifecycleAction: "Activate")),
                schemaName, 1, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status200OK);

        // 2. Create submission session (no explicit ?version -> FloatPatch stamps "1.0.*")
        var created = (await createEndpoint.HandleAsync(
                HttpRequestBuilder.Empty(),
                schemaName,
                CancellationToken.None))
            .ShouldBeApiSuccess<CreateSubmissionResult>(StatusCodes.Status201Created);

        created.Version.Should().Be(1);
        var submissionId = created.SubmissionId;

        // 3. Submit & activate patch v2 (1.0.1) which additionally requires siteCode
        (await submitEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new SubmitSchemaBodyDto(
                    SchemaJson: PinningV2PatchSchemaJson,
                    IdentifierConfig: urnIdentifier,
                    SemanticVersion: "1.0.1")),
                schemaName, 2, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status201Created);

        (await scheduleEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new ScheduleSchemaBodyDto(
                    EffectiveFromUtc: DateTimeOffset.UtcNow.AddMinutes(-1),
                    LifecycleAction: "Activate",
                    ConflictResolution: nameof(ActiveVersionConflictResolution.RunInParallel))),
                schemaName, 2, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status200OK);

        // Act 1 — Upload draft valid under v1 (1.0.0) but missing siteCode required by floated v2 (1.0.1)
        var firstUpdate = (await updateEndpoint.HandleAsync(
                HttpRequestBuilder.FromRaw("""{"urn":"104521"}"""),
                submissionId,
                CancellationToken.None))
            .ShouldBeApiSuccess<UpdateSubmissionResult>(StatusCodes.Status200OK);

        firstUpdate.IsSuccessful.Should().BeFalse();
        firstUpdate.PendingErrors.Should().NotBeEmpty();

        var draftStatusBeforeFix = (await statusEndpoint.HandleAsync(
                HttpRequestBuilder.Empty(),
                submissionId,
                CancellationToken.None))
            .ShouldBeApiSuccess<GetSubmissionStatusResult>(StatusCodes.Status200OK);

        draftStatusBeforeFix.SchemaVersion.Should().Be(2);
        draftStatusBeforeFix.IsReadyToFinalise.Should().BeFalse();
        draftStatusBeforeFix.PendingErrors.Should().NotBeEmpty();

        // Act 2 — Patch in siteCode so merged draft satisfies floated v2 (1.0.1), verify status & finalise
        var secondUpdate = (await updateEndpoint.HandleAsync(
                HttpRequestBuilder.FromRaw("""{"siteCode":"SITE-NORTH"}"""),
                submissionId,
                CancellationToken.None))
            .ShouldBeApiSuccess<UpdateSubmissionResult>(StatusCodes.Status200OK);

        secondUpdate.IsSuccessful.Should().BeTrue();
        secondUpdate.PendingErrors.Should().BeEmpty();

        var draftStatusReady = (await statusEndpoint.HandleAsync(
                HttpRequestBuilder.Empty(),
                submissionId,
                CancellationToken.None))
            .ShouldBeApiSuccess<GetSubmissionStatusResult>(StatusCodes.Status200OK);

        draftStatusReady.SchemaVersion.Should().Be(2);
        draftStatusReady.IsReadyToFinalise.Should().BeTrue();
        draftStatusReady.Status.Key.Should().Be(SubmissionLifecycleState.Draft);

        var finalised = (await finaliseEndpoint.HandleAsync(
                HttpRequestBuilder.Empty(),
                submissionId,
                CancellationToken.None))
            .ShouldBeApiSuccess<FinaliseSubmissionResult>(StatusCodes.Status200OK);

        // Assert — Finalise, post-finalise status, session envelope, query repository, and processed blob all reflect v2 (1.0.1)
        finalised.SchemaVersion.Should().Be(2);
        finalised.Status.Key.Should().Be(SubmissionLifecycleState.Finalised);
        Uri.UnescapeDataString(finalised.ProcessedBlobUri)
            .Should().Contain($"/schema={schemaName}/v=2/{submissionId}/payload.json");

        var finalisedStatus = (await statusEndpoint.HandleAsync(
                HttpRequestBuilder.Empty(),
                submissionId,
                CancellationToken.None))
            .ShouldBeApiSuccess<GetSubmissionStatusResult>(StatusCodes.Status200OK);

        finalisedStatus.Status.Key.Should().Be(SubmissionLifecycleState.Finalised);
        finalisedStatus.SchemaVersion.Should().Be(2);

        var persistedSession = (await floatPatchHarness.Get<ISubmissionInfrastructure>()
            .GetSessionAsync(submissionId, CancellationToken.None)).ShouldSucceed();
        persistedSession.SchemaVersion.Should().Be(1);
        persistedSession.InitialSemanticVersion.Should().Be("1.0.0");
        persistedSession.PinnedVersionPattern.Should().Be("1.0.*");
        persistedSession.ResolvedSchemaVersion.Should().Be(2);
        persistedSession.ResolvedSemanticVersion.Should().Be("1.0.1");
        persistedSession.EffectiveSchemaVersion.Should().Be(2);

        var processedContainer = floatPatchHarness.BlobClient.GetBlobContainerClient(floatPatchHarness.ProcessedContainerName);
        var processedBlobName = $"urn=104521/schema={schemaName}/v=2/{submissionId}/payload.json";
        var processedProps = await processedContainer.GetBlobClient(processedBlobName).GetPropertiesAsync();
        processedProps.Value.Metadata["schema_version"].Should().Be("2");
        processedProps.Value.Metadata["resolved_semantic_version"].Should().Be("1.0.1");

        var queryResults = (await floatPatchHarness.Get<ISubmissionQueryRepository>()
            .ListSubmissionsAsync(schemaName: schemaName, schemaVersion: 2, cancellationToken: CancellationToken.None)).ShouldSucceed();
        queryResults.Should().ContainSingle(s => s.SubmissionId == submissionId && s.SchemaVersion == 2);
    }

    [Fact]
    public async Task PatchScheduleSchemaEndpoint_With_Invalid_ConflictResolution_Should_Return_422_SchemaInvalidSchedule()
    {
        // Arrange
        var schemaName = IntegrationEndpointHarness.UniqueName("sched_bad_res");
        await _harness.SubmitAndActivateSchemaAsync(schemaName, 1, JsonSchemaFixtures.ValidV1Schema);

        (await _harness.Get<PostSubmitSchemaEndpoint>().HandleAsync(
                HttpRequestBuilder.FromJson(new SubmitSchemaBodyDto(SchemaJson: JsonSchemaFixtures.ValidV1Schema)),
                schemaName, 2, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status201Created);

        // Act
        var result = await _harness.Get<PatchScheduleSchemaEndpoint>().HandleAsync(
            HttpRequestBuilder.FromJson(new ScheduleSchemaBodyDto(
                LifecycleAction: "Activate",
                ConflictResolution: "InvalidChoice",
                ConfirmMissingEffectiveDate: true)),
            schemaName, 2, CancellationToken.None);

        // Assert — PatchScheduleSchemaEndpoint returns Error.Validation(ErrorCodes.SchemaInvalidSchedule) -> 422 Unprocessable Entity
        var problem = result.ShouldBeApiFailure<ScheduleSchemaResult>(
            StatusCodes.Status422UnprocessableEntity,
            ErrorCodes.SchemaInvalidSchedule.GetName());
        problem.Detail.Should().Contain("InvalidChoice");
    }

    [Fact]
    public async Task PatchScheduleSchemaEndpoint_With_DeprecatePrevious_Should_Activate_V2_And_Deprecate_V1()
    {
        // Arrange
        var schemaName = await SubmitActiveV1AndValidatedV2Async("sched_dep");
        var scheduleEndpoint = _harness.Get<PatchScheduleSchemaEndpoint>();
        var detailEndpoint = _harness.Get<GetAdminSchemaVersionDetailEndpoint>();

        // Act
        var scheduled = (await scheduleEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new ScheduleSchemaBodyDto(
                    LifecycleAction: "Activate",
                    ConflictResolution: nameof(ActiveVersionConflictResolution.DeprecatePrevious),
                    ConfirmMissingEffectiveDate: true)),
                schemaName, 2, CancellationToken.None))
            .ShouldBeApiSuccess<ScheduleSchemaResult>(StatusCodes.Status200OK);

        var v1Detail = (await detailEndpoint.HandleAsync(HttpRequestBuilder.Empty(), schemaName, 1, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);
        var v2Detail = (await detailEndpoint.HandleAsync(HttpRequestBuilder.Empty(), schemaName, 2, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);

        // Assert
        scheduled.State.Key.Should().Be(SchemaLifecycleState.Active);
        v1Detail.State.Key.Should().Be(SchemaLifecycleState.Deprecated);
        v2Detail.State.Key.Should().Be(SchemaLifecycleState.Active);
    }

    [Fact]
    public async Task PatchScheduleSchemaEndpoint_With_RunInParallel_Should_Keep_Both_V1_And_V2_Active()
    {
        // Arrange
        var schemaName = await SubmitActiveV1AndValidatedV2Async("sched_par");
        var scheduleEndpoint = _harness.Get<PatchScheduleSchemaEndpoint>();
        var detailEndpoint = _harness.Get<GetAdminSchemaVersionDetailEndpoint>();

        // Act
        var scheduled = (await scheduleEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new ScheduleSchemaBodyDto(
                    LifecycleAction: "Activate",
                    ConflictResolution: nameof(ActiveVersionConflictResolution.RunInParallel),
                    ConfirmMissingEffectiveDate: true)),
                schemaName, 2, CancellationToken.None))
            .ShouldBeApiSuccess<ScheduleSchemaResult>(StatusCodes.Status200OK);

        var v1Detail = (await detailEndpoint.HandleAsync(HttpRequestBuilder.Empty(), schemaName, 1, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);
        var v2Detail = (await detailEndpoint.HandleAsync(HttpRequestBuilder.Empty(), schemaName, 2, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);

        // Assert
        scheduled.State.Key.Should().Be(SchemaLifecycleState.Active);
        v1Detail.State.Key.Should().Be(SchemaLifecycleState.Active);
        v2Detail.State.Key.Should().Be(SchemaLifecycleState.Active);
    }

    [Fact]
    public async Task PatchScheduleSchemaEndpoint_With_ScheduleInstead_And_Future_EffectiveFrom_Should_Schedule_V2_And_Leave_V1_Active()
    {
        // Arrange
        var schemaName = await SubmitActiveV1AndValidatedV2Async("sched_fut");
        var scheduleEndpoint = _harness.Get<PatchScheduleSchemaEndpoint>();
        var detailEndpoint = _harness.Get<GetAdminSchemaVersionDetailEndpoint>();
        var futureStart = DateTimeOffset.UtcNow.AddDays(3);

        // Act
        var scheduled = (await scheduleEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new ScheduleSchemaBodyDto(
                    EffectiveFromUtc: futureStart,
                    LifecycleAction: "Activate",
                    ConflictResolution: nameof(ActiveVersionConflictResolution.ScheduleInstead))),
                schemaName, 2, CancellationToken.None))
            .ShouldBeApiSuccess<ScheduleSchemaResult>(StatusCodes.Status200OK);

        var v1Detail = (await detailEndpoint.HandleAsync(HttpRequestBuilder.Empty(), schemaName, 1, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);
        var v2Detail = (await detailEndpoint.HandleAsync(HttpRequestBuilder.Empty(), schemaName, 2, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);

        // Assert
        scheduled.State.Key.Should().Be(SchemaLifecycleState.Scheduled);
        v1Detail.State.Key.Should().Be(SchemaLifecycleState.Active);
        v2Detail.State.Key.Should().Be(SchemaLifecycleState.Scheduled);
        v2Detail.EffectiveFromUtc.Should().BeCloseTo(futureStart, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task PostVerifySchemaEndpoint_With_Configured_InternalGroup_Should_Pass_Schema_Without_Urn_Identifier()
    {
        // Arrange
        const string internalGroup = "internal-governed";
        using var configuredHarness = new IntegrationEndpointHarness(
            fixture,
            configurationOverrides: new Dictionary<string, string?>
            {
                [$"ContractGroups:Groups:{internalGroup}:StepDefaults:identifier-extraction"] = "false",
                [$"ContractGroups:Groups:{internalGroup}:AnalyserProfile:IdentifierAlignment"] = nameof(AnalyserCheckSeverity.Off)
            });

        var verifyEndpoint = configuredHarness.Get<PostVerifySchemaEndpoint>();
        var request = HttpRequestBuilder.FromJson(new VerifySchemaBodyDto(
            SchemaJson: NoUrnQaIngestSchemaJson,
            SampleValidFixtures: ["""{"check_code":"CHK-001","metric_value":42}"""],
            Group: internalGroup));

        // Act
        var result = (await verifyEndpoint.HandleAsync(request, CancellationToken.None))
            .ShouldBeApiSuccess<VerifySchemaResult>(StatusCodes.Status200OK);

        // Assert
        result.IsSuccessful.Should().BeTrue();
        result.SyntaxErrors.Should().BeEmpty();
        result.FixtureErrors.Should().BeEmpty();
    }

    private async Task<string> SubmitActiveV1AndValidatedV2Async(string prefix)
    {
        var schemaName = IntegrationEndpointHarness.UniqueName(prefix);
        var submitEndpoint = _harness.Get<PostSubmitSchemaEndpoint>();
        var scheduleEndpoint = _harness.Get<PatchScheduleSchemaEndpoint>();

        (await submitEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new SubmitSchemaBodyDto(SchemaJson: JsonSchemaFixtures.ValidV1Schema)),
                schemaName, 1, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status201Created);

        (await scheduleEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new ScheduleSchemaBodyDto(
                    EffectiveFromUtc: DateTimeOffset.UtcNow.AddMinutes(-5),
                    LifecycleAction: "Activate")),
                schemaName, 1, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status200OK);

        (await submitEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new SubmitSchemaBodyDto(SchemaJson: JsonSchemaFixtures.ValidV1Schema)),
                schemaName, 2, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status201Created);

        return schemaName;
    }
}
