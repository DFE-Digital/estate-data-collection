using System.Net;
using System.Text;
using AwesomeAssertions;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.UseCases.Schemas.ScheduleSchema;
using EstateDataCollection.AzureFunctions.Admin.Events;
using EstateDataCollection.AzureFunctions.Admin.Models.Dtos;
using EstateDataCollection.AzureFunctions.Admin.Routes.Admin;
using EstateDataCollection.AzureFunctions.Admin.Routes.Api;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Web.Models.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Common.Fixtures;
using EstateDataCollection.Tests.Integration.Builders;
using EstateDataCollection.Tests.Integration.Extensions;
using EstateDataCollection.Tests.Integration.Fixtures;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace EstateDataCollection.Tests.Integration.EndToEnd;

[Collection("AzuriteCollection")]
public sealed class ContractGroupAndScheduleGovernanceIntegrationTests(AzuriteFixture fixture)
    : IDisposable
{
    private readonly IntegrationEndpointHarness _harness = new(fixture);
    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task AdminApi_Schedule_Activating_V2_Over_Active_V1_Should_Return_409_Prompt_Then_Retire_V1_On_Confirmation()
    {
        // Arrange
        var schemaName = IntegrationEndpointHarness.UniqueName("gov_api");
        var submitEndpoint = _harness.Get<PostSubmitSchemaEndpoint>();
        var scheduleEndpoint = _harness.Get<PatchScheduleSchemaEndpoint>();
        var detailEndpoint = _harness.Get<GetAdminSchemaVersionDetailEndpoint>();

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

        // Act 1: Activate v2 without effective date or conflict resolution -> 409 Conflict with typed prompt
        var conflictResult = await scheduleEndpoint.HandleAsync(
            HttpRequestBuilder.FromJson(new ScheduleSchemaBodyDto(LifecycleAction: "Activate")),
            schemaName, 2, CancellationToken.None);

        // Assert 1
        var objectResult = conflictResult.Should().BeOfType<ObjectResult>().Subject;
        objectResult.StatusCode.Should().Be(StatusCodes.Status409Conflict);

        var envelope = objectResult.Value.Should().BeOfType<ApiResponse<ScheduleSchemaResult>>().Subject;
        envelope.Successful.Should().BeFalse();
        envelope.Problem.Should().NotBeNull();
        envelope.Problem!.Title.Should().Be(ErrorCodes.SchemaActivationRequiresConfirmation.GetName());
        envelope.Problem.Extensions.Should().ContainKey("details");

        var prompt = envelope.Problem.Extensions["details"]
            .Should().BeOfType<SchemaActivationConfirmationPrompt>().Subject;
        prompt.SchemaName.Should().Be(schemaName);
        prompt.TargetVersion.Should().Be(2);
        prompt.MissingEffectiveDateWarning.Should().BeTrue();
        prompt.HasActiveVersionConflict.Should().BeTrue();
        prompt.Warnings.Should().HaveCountGreaterThanOrEqualTo(2);
        prompt.ActiveVersions.Should().ContainSingle(v => v.Version == 1 && v.State.Key == SchemaLifecycleState.Active);
        prompt.AllowedResolutions.Select(r => r.Key).Should().Contain(
        [
            ActiveVersionConflictResolution.RetirePreviousImmediately,
            ActiveVersionConflictResolution.DeprecatePrevious,
            ActiveVersionConflictResolution.RunInParallel,
            ActiveVersionConflictResolution.ScheduleInstead
        ]);

        // Act 2: Resubmit with conflictResolution + confirmMissingEffectiveDate
        var confirmResult = (await scheduleEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new ScheduleSchemaBodyDto(
                    LifecycleAction: "Activate",
                    ConflictResolution: nameof(ActiveVersionConflictResolution.RetirePreviousImmediately),
                    ConfirmMissingEffectiveDate: true)),
                schemaName, 2, CancellationToken.None))
            .ShouldBeApiSuccess<ScheduleSchemaResult>(StatusCodes.Status200OK);

        var v1Detail = (await detailEndpoint.HandleAsync(HttpRequestBuilder.Empty(), schemaName, 1, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);
        var v2Detail = (await detailEndpoint.HandleAsync(HttpRequestBuilder.Empty(), schemaName, 2, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);

        // Assert 2
        confirmResult.State.Key.Should().Be(SchemaLifecycleState.Active);
        v1Detail.State.Key.Should().Be(SchemaLifecycleState.Retired);
        v2Detail.State.Key.Should().Be(SchemaLifecycleState.Active);
    }

    [Fact]
    public async Task AdminUi_Schedule_Activating_V2_Over_Active_V1_Should_Render_409_Banner_Then_Redirect_And_Retire_V1()
    {
        // Arrange
        var schemaName = IntegrationEndpointHarness.UniqueName("gov_ui");
        var submitEndpoint = _harness.Get<PostSubmitSchemaEndpoint>();
        var scheduleApi = _harness.Get<PatchScheduleSchemaEndpoint>();
        var scheduleUiSubmit = _harness.Get<PostScheduleSchemaSubmitEndpoint>();
        var detailApi = _harness.Get<GetAdminSchemaVersionDetailEndpoint>();

        (await submitEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new SubmitSchemaBodyDto(SchemaJson: JsonSchemaFixtures.ValidV1Schema)),
                schemaName, 1, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status201Created);

        (await scheduleApi.HandleAsync(
                HttpRequestBuilder.FromJson(new ScheduleSchemaBodyDto(
                    EffectiveFromUtc: DateTimeOffset.UtcNow.AddMinutes(-5),
                    LifecycleAction: "Activate")),
                schemaName, 1, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status200OK);

        (await submitEndpoint.HandleAsync(
                HttpRequestBuilder.FromJson(new SubmitSchemaBodyDto(SchemaJson: JsonSchemaFixtures.ValidV1Schema)),
                schemaName, 2, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status201Created);

        // Act 1: Submit Admin UI form without effective date or conflict resolution -> 409 HTML confirmation banner
        var initialForm = await HttpRequestBuilder.FromFormAsync(new Dictionary<string, string?>
        {
            ["lifecycleAction"] = "Activate"
        });
        var conflictHtmlResult = await scheduleUiSubmit.HandleAsync(initialForm, schemaName, 2, CancellationToken.None);

        // Assert 1
        var contentResult = conflictHtmlResult.Should().BeOfType<ContentResult>().Subject;
        contentResult.StatusCode.Should().Be(StatusCodes.Status409Conflict);

        var html = WebUtility.HtmlDecode(contentResult.Content!);
        html.Should().Contain("govuk-notification-banner");
        html.Should().Contain("id=\"activation-confirmation-title\"");
        html.Should().Contain("Currently active version(s)");
        html.Should().Contain("name=\"conflictResolution\"");
        html.Should().Contain("value=\"RetirePreviousImmediately\"");
        html.Should().Contain("name=\"confirmMissingEffectiveDate\"");

        // Act 2: Resubmit form with resolution + missing effective date confirmation
        var confirmedForm = await HttpRequestBuilder.FromFormAsync(new Dictionary<string, string?>
        {
            ["lifecycleAction"] = "Activate",
            ["conflictResolution"] = nameof(ActiveVersionConflictResolution.RetirePreviousImmediately),
            ["confirmMissingEffectiveDate"] = "true"
        });
        var redirectResult = await scheduleUiSubmit.HandleAsync(confirmedForm, schemaName, 2, CancellationToken.None);

        var v1Detail = (await detailApi.HandleAsync(HttpRequestBuilder.Empty(), schemaName, 1, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);
        var v2Detail = (await detailApi.HandleAsync(HttpRequestBuilder.Empty(), schemaName, 2, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);

        // Assert 2
        redirectResult.Should().BeOfType<RedirectResult>()
            .Which.Url.Should().Be($"/manage/contracts/{schemaName}/2/details?notice=scheduled");
        v1Detail.State.Key.Should().Be(SchemaLifecycleState.Retired);
        v2Detail.State.Key.Should().Be(SchemaLifecycleState.Active);
    }

    [Fact]
    public async Task GroupNamespaced_Draft_Ingestion_Should_Enforce_Configured_InternalGroup_AutoActivation_And_Submission_SemVer_Governance()
    {
        // Arrange
        const string rapidGroup = "internal-rapid";
        using var configuredHarness = new IntegrationEndpointHarness(
            fixture,
            configurationOverrides: new Dictionary<string, string?>
            {
                [$"ContractGroups:Groups:{rapidGroup}:StepDefaults:identifier-extraction"] = "false",
                [$"ContractGroups:Groups:{rapidGroup}:StepDefaults:cross-submission-enrichment"] = "false",
                [$"ContractGroups:Groups:{rapidGroup}:StepDefaults:cde-view-enrichment"] = "false",
                [$"ContractGroups:Groups:{rapidGroup}:AnalyserProfile:IdentifierAlignment"] = nameof(AnalyserCheckSeverity.Off),
                [$"ContractGroups:Groups:{rapidGroup}:UpdatePolicy:AutoIncrementPatchWhenSameOrLower"] = "true",
                [$"ContractGroups:Groups:{rapidGroup}:UpdatePolicy:InitialVersion"] = nameof(SchemaIngestionAction.AutoActivate),
                [$"ContractGroups:Groups:{rapidGroup}:UpdatePolicy:Patch"] = nameof(SchemaIngestionAction.AutoActivate),
                [$"ContractGroups:Groups:{rapidGroup}:UpdatePolicy:Minor"] = nameof(SchemaIngestionAction.AutoActivate),
                [$"ContractGroups:Groups:{rapidGroup}:UpdatePolicy:Major"] = nameof(SchemaIngestionAction.StageAsValidated),
                [$"ContractGroups:Groups:{rapidGroup}:UpdatePolicy:SameOrLower"] = nameof(SchemaIngestionAction.AutoActivate),
                [$"ContractGroups:Groups:{rapidGroup}:UpdatePolicy:MissingEffectiveDate"] = nameof(MissingEffectiveDatePolicy.DefaultToImmediateUtcNow),
                [$"ContractGroups:Groups:{rapidGroup}:UpdatePolicy:ExistingActiveVersion"] = nameof(ActiveVersionConflictPolicy.AutoRetirePrevious),
                [$"ContractGroups:Groups:{rapidGroup}:UpdatePolicy:InFlightPinning"] = nameof(InFlightPinningStrategy.FloatLatestActive)
            });

        var qaSchemaName = IntegrationEndpointHarness.UniqueName("rapid_out");
        var subSchemaName = IntegrationEndpointHarness.UniqueName("sub_form");
        var draftContainer = configuredHarness.BlobClient.GetBlobContainerClient(configuredHarness.DraftSchemasContainerName);
        await draftContainer.CreateIfNotExistsAsync();

        var ingestEvent = configuredHarness.Get<IngestDraftSchemaEvent>();
        var detailEndpoint = configuredHarness.Get<GetAdminSchemaVersionDetailEndpoint>();

        // 1. Configured internal-rapid v1.0.0 without URN -> auto-activates as v1
        var qaYamlV1 = BuildQaResultsOdcsYaml(qaSchemaName, "1.0.0");
        var qaPath = $"{rapidGroup}/{qaSchemaName}.odcs.yaml";
        await draftContainer.GetBlobClient(qaPath).UploadAsync(BinaryData.FromString(qaYamlV1), overwrite: true);
        using var qaStreamV1 = new MemoryStream(Encoding.UTF8.GetBytes(qaYamlV1));

        var qaIngestV1 = (await ingestEvent.HandleAsync(qaStreamV1, qaPath, CancellationToken.None)).ShouldSucceed();
        qaIngestV1.Status.Key.Should().Be(DraftIngestionStatus.AutoActivated);
        qaIngestV1.Version.Should().Be(1);
        qaIngestV1.Group.Should().Be(rapidGroup);
        qaIngestV1.SemanticVersion.Should().Be("1.0.0");

        var qaV1Detail = (await detailEndpoint.HandleAsync(HttpRequestBuilder.Empty(), qaSchemaName, 1, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);
        qaV1Detail.State.Key.Should().Be(SchemaLifecycleState.Active);
        qaV1Detail.Group.Should().Be(rapidGroup);
        qaV1Detail.SemanticVersion.Should().Be("1.0.0");

        // 2. Configured internal-rapid v1.0.1 -> auto-activates as v2 and retires v1 (AutoRetirePrevious)
        var qaYamlV2 = BuildQaResultsOdcsYaml(qaSchemaName, "1.0.1");
        await draftContainer.GetBlobClient(qaPath).UploadAsync(BinaryData.FromString(qaYamlV2), overwrite: true);
        using var qaStreamV2 = new MemoryStream(Encoding.UTF8.GetBytes(qaYamlV2));

        var qaIngestV2 = (await ingestEvent.HandleAsync(qaStreamV2, qaPath, CancellationToken.None)).ShouldSucceed();
        qaIngestV2.Status.Key.Should().Be(DraftIngestionStatus.AutoActivated);
        qaIngestV2.Version.Should().Be(2);
        qaIngestV2.SemanticVersion.Should().Be("1.0.1");

        var qaV1After = (await detailEndpoint.HandleAsync(HttpRequestBuilder.Empty(), qaSchemaName, 1, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);
        var qaV2After = (await detailEndpoint.HandleAsync(HttpRequestBuilder.Empty(), qaSchemaName, 2, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);
        qaV1After.State.Key.Should().Be(SchemaLifecycleState.Retired);
        qaV2After.State.Key.Should().Be(SchemaLifecycleState.Active);

        // 3. submission v1.0.0 -> stages as Validated (manual governance)
        var subYamlV1 = BuildSubmissionOdcsYaml(subSchemaName, "1.0.0");
        var subPath = $"submission/{subSchemaName}.odcs.yaml";
        await draftContainer.GetBlobClient(subPath).UploadAsync(BinaryData.FromString(subYamlV1), overwrite: true);
        using var subStreamV1 = new MemoryStream(Encoding.UTF8.GetBytes(subYamlV1));

        var subIngestV1 = (await ingestEvent.HandleAsync(subStreamV1, subPath, CancellationToken.None)).ShouldSucceed();
        subIngestV1.Status.Key.Should().Be(DraftIngestionStatus.Promoted);
        subIngestV1.Version.Should().Be(1);
        subIngestV1.Group.Should().Be(ContractGroupNames.Submission);
        subIngestV1.SemanticVersion.Should().Be("1.0.0");

        var subV1Detail = (await detailEndpoint.HandleAsync(HttpRequestBuilder.Empty(), subSchemaName, 1, CancellationToken.None))
            .ShouldBeApiSuccess<SchemaVersionDetail>(StatusCodes.Status200OK);
        subV1Detail.State.Key.Should().Be(SchemaLifecycleState.Validated);

        // 4. Re-uploading submission v1.0.0 -> rejected with Schema.VersionRejectedByPolicy (SameOrLower)
        await draftContainer.GetBlobClient(subPath).UploadAsync(BinaryData.FromString(subYamlV1), overwrite: true);
        using var subStreamDup = new MemoryStream(Encoding.UTF8.GetBytes(subYamlV1));

        var subIngestDup = await ingestEvent.HandleAsync(subStreamDup, subPath, CancellationToken.None);
        subIngestDup.ShouldFailWith(ErrorCodes.SchemaVersionRejectedByPolicy.GetName());
    }

    private static string BuildQaResultsOdcsYaml(string name, string semVer) =>
        $"""
        apiVersion: v3.2.0
        kind: DataContract
        id: {name}
        name: {name}
        version: "{semVer}"
        status: active
        schema:
          - name: qa_result
            logicalType: object
            properties:
              - name: check_code
                physicalType: string
                logicalType: string
                required: true
              - name: score
                physicalType: integer
                logicalType: integer
                required: true
        """;

    private static string BuildSubmissionOdcsYaml(string name, string semVer) =>
        $"""
        apiVersion: v3.2.0
        kind: DataContract
        id: {name}
        name: {name}
        version: "{semVer}"
        status: active
        schema:
          - name: submission
            logicalType: object
            properties:
              - name: urn
                physicalType: string
                logicalType: string
                required: true
              - name: pupil_count
                physicalType: integer
                logicalType: integer
                required: true
        """;
}
