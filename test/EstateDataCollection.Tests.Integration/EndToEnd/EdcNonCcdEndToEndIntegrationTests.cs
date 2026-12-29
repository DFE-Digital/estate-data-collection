using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.AzureFunctions.Admin.Events;
using EstateDataCollection.AzureFunctions.Admin.Models.Dtos;
using EstateDataCollection.AzureFunctions.Admin.Routes.Api;
using EstateDataCollection.AzureFunctions.Public.Routes;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Tests.Common.Builders.Contracts;
using EstateDataCollection.Tests.Common.Builders.Payloads;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Integration.Builders;
using EstateDataCollection.Tests.Integration.Extensions;
using EstateDataCollection.Tests.Integration.Fixtures;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace EstateDataCollection.Tests.Integration.EndToEnd;

[Collection("AzuriteCollection")]
public sealed class EdcNonCcdEndToEndIntegrationTests(AzuriteFixture fixture)
    : IDisposable
{
    private readonly IntegrationEndpointHarness _harness = new(fixture, services => services.AddContractDialect<EdcSurveyEnvelopeV1Dialect>());

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task EdcNonCcd_DraftIngest_Schedule_LiveSubmit_And_Promote_Should_Stamp_Headers_And_Extract_Urn()
    {
        // Arrange — pure in-memory EDC Survey v1.1.0 contract, companion reference data, and minimal payload
        var uniqueId = IntegrationEndpointHarness.UniqueName("edc-nonccd");
        var patchedYaml = EdcSurveyV1ContractBuilder.BuildNonCcdOdcsYaml(contractId: uniqueId);
        var refDataYaml = EdcSurveyV1ContractBuilder.NonCcdReferenceDataYaml;
        var minimalFixtureJson = EdcSurveyV1PayloadBuilder.BuildMinimalPayloadJson();

        var draftContainer = _harness.BlobClient.GetBlobContainerClient(_harness.DraftSchemasContainerName);
        await draftContainer.CreateIfNotExistsAsync();

        var odcsBlobPath = $"{uniqueId}.odcs.yaml";
        await draftContainer.GetBlobClient(odcsBlobPath)
            .UploadAsync(BinaryData.FromString(patchedYaml), overwrite: true);
        await draftContainer.GetBlobClient($"{uniqueId}.reference-data.yaml")
            .UploadAsync(BinaryData.FromString(refDataYaml), overwrite: true);
        await draftContainer.GetBlobClient($"{uniqueId}.meta.json")
            .UploadAsync(BinaryData.FromString(JsonSerializer.Serialize(new
            {
                validationPolicy = new SchemaValidationPolicy
                {
                    DraftMergeStrategy = DraftMergeStrategy.KeyedArray
                }.WithAllowEmptyCatalogueTagWarnings()
            })), overwrite: true);

        using var odcsStream = new MemoryStream(Encoding.UTF8.GetBytes(patchedYaml));

        // Act 1 — Ingest draft schema (will land in PendingSignOff due to draft workbook's 11 >64 char codes or warnings)
        var ingestResult = (await _harness.Get<IngestDraftSchemaEvent>()
            .HandleAsync(odcsStream, odcsBlobPath, CancellationToken.None)).ShouldSucceed();

        ingestResult.SchemaName.Should().Be(uniqueId);
        ingestResult.Promoted.Should().BeTrue();

        // Sign off warnings (e.g. empty CDR_* lists & yyyy-MM-dd drift) before scheduling
        (await _harness.Get<PatchSignOffSchemaEndpoint>().HandleAsync(
                HttpRequestBuilder.FromJson(new SignOffSchemaBodyDto("estates-lead@education.gov.uk")),
                uniqueId,
                1,
                CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status200OK);

        // Act 2 — Schedule and submit live payload omitting server-owned envelope headers
        var scheduleDto = new ScheduleSchemaBodyDto(
            EffectiveFromUtc: DateTimeOffset.UtcNow.AddMinutes(-1),
            EffectiveToUtc: DateTimeOffset.UtcNow.AddDays(30));

        (await _harness.Get<PatchScheduleSchemaEndpoint>().HandleAsync(
                HttpRequestBuilder.FromJson(scheduleDto), uniqueId, 1, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status200OK);

        var subId = await _harness.CreateDraftSubmissionAsync(uniqueId, 1);

        var payloadNode = JsonNode.Parse(minimalFixtureJson)!.AsObject();
        payloadNode.Remove("submissionId");
        payloadNode.Remove("collectionId");
        payloadNode.Remove("contractId");
        payloadNode.Remove("contractVersion");
        payloadNode.Remove("schemaVersion");
        payloadNode.Remove("status");
        payloadNode.Remove("createdAt");
        payloadNode.Remove("submittedAt");
        payloadNode.Remove("submittedBy");

        var updateRes = (await _harness.Get<PutUpdateSubmissionEndpoint>().HandleAsync(
                HttpRequestBuilder.FromRaw(payloadNode.ToJsonString()),
                subId,
                CancellationToken.None))
            .ShouldBeApiSuccess<UpdateSubmissionResult>(StatusCodes.Status200OK);
        updateRes.IsSuccessful.Should().BeTrue();

        var finaliseRes = (await _harness.Get<PostFinaliseSubmissionEndpoint>().HandleAsync(
                HttpRequestBuilder.Empty(),
                subId,
                CancellationToken.None))
            .ShouldBeApiSuccess<FinaliseSubmissionResult>(StatusCodes.Status200OK);

        // Assert
        finaliseRes.Identifier.Should().Be("100000");
        finaliseRes.IdentifierType.Should().Be("URN");
        finaliseRes.Status.Key.Should().Be(SubmissionLifecycleState.Finalised);
    }
}
