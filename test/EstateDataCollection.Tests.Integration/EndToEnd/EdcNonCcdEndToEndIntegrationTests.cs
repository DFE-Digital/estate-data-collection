using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.UseCases.Files.InitFileUpload;
using EstateDataCollection.Application.UseCases.Schemas.SubmitSchema;
using EstateDataCollection.Application.UseCases.Schemas.VerifySchema;
using EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.Application.UseCases.Workflow.GetValidationEngines;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowCatalog;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.AzureFunctions.Admin.Events;
using EstateDataCollection.AzureFunctions.Admin.Models.Dtos;
using EstateDataCollection.AzureFunctions.Admin.Routes.Admin;
using EstateDataCollection.AzureFunctions.Admin.Routes.Api;
using EstateDataCollection.AzureFunctions.Public.Routes;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure;
using EstateDataCollection.Tests.Common.Builders.Contracts;
using EstateDataCollection.Tests.Common.Builders.Payloads;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Integration.Builders;
using EstateDataCollection.Tests.Integration.Extensions;
using EstateDataCollection.Tests.Integration.Fixtures;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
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
        await IngestSignOffAndScheduleNonCcdAsync(uniqueId);

        var subId = await _harness.CreateDraftSubmissionAsync(uniqueId, 1);

        var payloadNode = StripServerHeaders(EdcSurveyV1PayloadBuilder.BuildMinimalPayload());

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

    [Fact]
    public async Task EdcNonCcd_MultiChunk_KeyedArray_DraftMerge_Should_Upsert_Across_Puts_And_Finalise()
    {
        // Arrange
        var uniqueId = IntegrationEndpointHarness.UniqueName("edc-merge");
        await IngestSignOffAndScheduleNonCcdAsync(uniqueId);

        var subId = await _harness.CreateDraftSubmissionAsync(uniqueId, 1);
        var fullMinimal = StripServerHeaders(EdcSurveyV1PayloadBuilder.BuildMinimalPayload());

        var allEntities = fullMinimal["entities"]!.AsArray().Select(e => e!.DeepClone()).ToList();
        var allAnswerSets = fullMinimal["answerSets"]!.AsArray().Select(a => a!.DeepClone()).ToList();
        var splitIndex = allAnswerSets.Count / 2;

        // Chunk 1: first half of entities + first half of answer sets (with an initial school name)
        var chunk1 = new JsonObject
        {
            ["rootEntityId"] = fullMinimal["rootEntityId"]!.DeepClone(),
            ["entities"] = new JsonArray(allEntities.Take(2).Select(e => e.DeepClone()).ToArray()),
            ["answerSets"] = new JsonArray(allAnswerSets.Take(splitIndex).Select(a => a.DeepClone()).ToArray())
        };

        // Chunk 2: remaining entities + remaining answer sets (plus evidence if present)
        var chunk2 = new JsonObject
        {
            ["entities"] = new JsonArray(allEntities.Skip(2).Select(e => e.DeepClone()).ToArray()),
            ["answerSets"] = new JsonArray(allAnswerSets.Skip(splitIndex).Select(a => a.DeepClone()).ToArray())
        };
        if (fullMinimal.TryGetPropertyValue("evidence", out var evidence) && evidence is not null)
        {
            chunk2["evidence"] = evidence.DeepClone();
        }

        // Act — two incremental PUT calls followed by Finalise
        (await _harness.Get<PutUpdateSubmissionEndpoint>().HandleAsync(
                HttpRequestBuilder.FromRaw(chunk1.ToJsonString()),
                subId,
                CancellationToken.None))
            .ShouldBeApiSuccess<UpdateSubmissionResult>(StatusCodes.Status200OK);

        var secondUpdate = (await _harness.Get<PutUpdateSubmissionEndpoint>().HandleAsync(
                HttpRequestBuilder.FromRaw(chunk2.ToJsonString()),
                subId,
                CancellationToken.None))
            .ShouldBeApiSuccess<UpdateSubmissionResult>(StatusCodes.Status200OK);
        secondUpdate.IsSuccessful.Should().BeTrue();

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

    [Fact]
    public async Task EdcNonCcd_Verify_And_Submit_Contract_With_ReferenceDataYaml_Should_Succeed_And_Persist()
    {
        // Arrange
        var uniqueId = IntegrationEndpointHarness.UniqueName("edc-api-sub");
        var (contractYaml, refDataYaml) = EdcSurveyV1ContractBuilder.NonCcd()
            .WithContractId(uniqueId)
            .WithReferenceData(r => r
                .AddScheme("CDR", "Condition Data Review")
                .AddElement("CDR-TEST-01", name: "Roof Structure", scheme: "CDR"))
            .BuildPair();
        var validPayload = EdcSurveyV1PayloadBuilder.BuildMinimalPayloadJson();
        var policy = new SchemaValidationPolicy
        {
            DraftMergeStrategy = DraftMergeStrategy.KeyedArray
        }.WithAllowEmptyCatalogueTagWarnings();

        // Act 1 — POST /api/contracts/verify with companion ReferenceDataYaml
        var verifyBody = new VerifySchemaBodyDto(
            OdcsYaml: contractYaml,
            SampleValidFixtures: [validPayload],
            ValidationPolicy: policy,
            ReferenceDataYaml: refDataYaml);

        var verifyRes = (await _harness.Get<PostVerifySchemaEndpoint>().HandleAsync(
                HttpRequestBuilder.FromJson(verifyBody),
                CancellationToken.None))
            .ShouldBeApiSuccess<VerifySchemaResult>(StatusCodes.Status200OK);
        verifyRes.IsSuccessful.Should().BeTrue();

        // Act 2 — POST /api/contracts/{schemaName}/versions/1 with companion ReferenceDataYaml
        var submitBody = new SubmitSchemaBodyDto(
            OdcsYaml: contractYaml,
            SampleValidFixtures: [validPayload],
            ValidationPolicy: policy,
            ReferenceDataYaml: refDataYaml);

        var submitRes = (await _harness.Get<PostSubmitSchemaEndpoint>().HandleAsync(
                HttpRequestBuilder.FromJson(submitBody),
                uniqueId,
                1,
                CancellationToken.None))
            .ShouldBeApiSuccess<SubmitSchemaResult>(StatusCodes.Status201Created);
        submitRes.SchemaName.Should().Be(uniqueId);
        submitRes.Version.Should().Be(1);

        // Verify companion reference-data.yaml was persisted to blob storage and hydrated into ResolvedSchema
        var reloadedSchema = (await _harness.Get<ISchemaRegistry>()
            .GetExplicitSchemaAsync(uniqueId, 1, CancellationToken.None)).ShouldSucceed();
        var reloadedEdc = reloadedSchema.DialectAttachments.GetEdcContract();
        reloadedEdc.Should().NotBeNull();
        reloadedEdc!.ElementCatalogue.Should().ContainSingle(e => e.Code == "CDR-TEST-01");

        // Act 3 — Sign off warnings, schedule, and run a live submission end-to-end
        (await _harness.Get<PatchSignOffSchemaEndpoint>().HandleAsync(
                HttpRequestBuilder.FromJson(new SignOffSchemaBodyDto("estates-lead@education.gov.uk")),
                uniqueId,
                1,
                CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status200OK);

        (await _harness.Get<PatchScheduleSchemaEndpoint>().HandleAsync(
                HttpRequestBuilder.FromJson(new ScheduleSchemaBodyDto(
                    EffectiveFromUtc: DateTimeOffset.UtcNow.AddMinutes(-1),
                    EffectiveToUtc: DateTimeOffset.UtcNow.AddDays(30))),
                uniqueId,
                1,
                CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status200OK);

        var subId = await _harness.CreateDraftSubmissionAsync(uniqueId, 1);
        var payloadNode = StripServerHeaders(EdcSurveyV1PayloadBuilder.BuildMinimalPayload());
        (await _harness.Get<PutUpdateSubmissionEndpoint>().HandleAsync(
                HttpRequestBuilder.FromRaw(payloadNode.ToJsonString()),
                subId,
                CancellationToken.None))
            .ShouldBeApiSuccess<UpdateSubmissionResult>(StatusCodes.Status200OK);

        var finaliseRes = (await _harness.Get<PostFinaliseSubmissionEndpoint>().HandleAsync(
                HttpRequestBuilder.Empty(),
                subId,
                CancellationToken.None))
            .ShouldBeApiSuccess<FinaliseSubmissionResult>(StatusCodes.Status200OK);
        finaliseRes.Identifier.Should().Be("100000");
        finaliseRes.Status.Key.Should().Be(SubmissionLifecycleState.Finalised);
    }

    [Fact]
    public async Task AdminApi_And_AdminUi_Introspection_Should_Expose_Registered_EdcSurveyV1_Dialect()
    {
        // Act 1 — GET /api/contracts/engines
        var enginesRes = (await _harness.Get<GetValidationEnginesEndpoint>().HandleAsync(
                HttpRequestBuilder.Empty(),
                CancellationToken.None))
            .ShouldBeApiSuccess<GetValidationEnginesResult>(StatusCodes.Status200OK);

        // Act 2 — GET /api/workflows
        var catalogRes = (await _harness.Get<GetWorkflowCatalogEndpoint>().HandleAsync(
                HttpRequestBuilder.Empty(),
                CancellationToken.None))
            .ShouldBeApiSuccess<GetWorkflowCatalogResult>(StatusCodes.Status200OK);

        // Act 3 — GET /manage/workflows (Admin UI HTML)
        var pageRes = await _harness.Get<GetWorkflowsPage>().HandleAsync(
            HttpRequestBuilder.Empty(),
            CancellationToken.None);
        var content = pageRes.Should().BeOfType<ContentResult>().Subject;

        // Assert
        enginesRes.Dialects.Should().ContainSingle(d =>
            d.DialectId == EdcSurveyEnvelopeV1Dialect.Id &&
            d.Version == "1.1.0" &&
            d.Capabilities.Contains(ContractDialectCapabilityNames.RuleEvaluation));

        catalogRes.Dialects.Should().ContainSingle(d =>
            d.DialectId == EdcSurveyEnvelopeV1Dialect.Id &&
            d.Capabilities.Count == 5);

        content.StatusCode.Should().Be(StatusCodes.Status200OK);
        content.Content.Should().Contain("workflow-dialects-table");
        content.Content.Should().Contain(EdcSurveyEnvelopeV1Dialect.Id);
    }

    [Fact]
    public async Task AdminUi_Workbench_Should_Render_ReferenceData_FilePicker_And_Persist_Companion_ReferenceDataYaml()
    {
        // Arrange
        var uniqueId = IntegrationEndpointHarness.UniqueName("edc-wb-ref");
        var (contractYaml, refDataYaml) = EdcSurveyV1ContractBuilder.NonCcd()
            .WithContractId(uniqueId)
            .WithReferenceData(r => r
                .AddScheme("CDR", "Condition Data Review")
                .AddElement("CDR-WB-01", name: "External Wall", scheme: "CDR"))
            .BuildPair();

        var formValues = new Dictionary<string, string?>
        {
            ["inputMode"] = "odcs",
            ["schemaName"] = uniqueId,
            ["version"] = "1",
            ["odcsYaml"] = contractYaml,
            ["referenceDataYaml"] = refDataYaml,
            ["identifierMode"] = "none"
        };

        // Act 1 — GET /manage/workbench exposes the reference-data file picker and textarea
        var getPage = await _harness.Get<GetWorkbenchPage>().HandleAsync(
            HttpRequestBuilder.Empty());
        var pageHtml = getPage.Should().BeOfType<ContentResult>().Subject.Content!;
        pageHtml.Should().Contain("data-load-target=\"referenceDataYaml\"");
        pageHtml.Should().Contain("name=\"referenceDataYaml\"");

        // Act 2 — POST /manage/workbench/verify forwards referenceDataYaml cleanly
        var verifyReq = await HttpRequestBuilder.FromFormAsync(formValues);
        var verifyRes = await _harness.Get<PostWorkbenchVerifyEndpoint>().HandleAsync(verifyReq, CancellationToken.None);
        var verifyHtml = verifyRes.Should().BeOfType<ContentResult>().Subject;
        verifyHtml.StatusCode.Should().Be(StatusCodes.Status200OK);

        // Act 3 — POST /manage/workbench/submit persists the contract + companion reference-data.yaml
        var submitReq = await HttpRequestBuilder.FromFormAsync(formValues);
        var submitRes = await _harness.Get<PostWorkbenchSubmitEndpoint>().HandleAsync(submitReq, CancellationToken.None);
        submitRes.Should().BeOfType<RedirectResult>()
            .Which.Url.Should().Be($"/manage/contracts/{uniqueId}/1/details?notice=submitted");

        // Assert — reloaded schema contains the companion reference-data catalogue
        var reloaded = (await _harness.Get<ISchemaRegistry>()
            .GetExplicitSchemaAsync(uniqueId, 1, CancellationToken.None)).ShouldSucceed();
        reloaded.DialectAttachments.GetEdcContract()!.ElementCatalogue
            .Should().ContainSingle(e => e.Code == "CDR-WB-01");
    }

    [Fact]
    public async Task EdcNonCcd_ClientFileId_Upload_Ready_And_FileManifestBinding_Should_CrossVerify_On_Finalise()
    {
        // Arrange — dedicated Azurite harness with file storage enabled + EdcSurveyV1 dialect
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var landingContainer = $"edc-landing-{suffix}";
        var bookmarksContainer = $"edc-bookmarks-{suffix}";
        await fixture.Client.GetBlobContainerClient(landingContainer).CreateIfNotExistsAsync();
        await fixture.Client.GetBlobContainerClient(bookmarksContainer).CreateIfNotExistsAsync();

        var configOverrides = new Dictionary<string, string?>
        {
            ["ConnectionStrings:BlobStorage"] = fixture.ConnectionString,
            ["ConnectionStrings:LandingBlobStorage"] = fixture.ConnectionString,
            ["Blob:Submission:WorkflowBookmarksContainerName"] = bookmarksContainer,
            ["Blob:Landing:ContainerName"] = landingContainer,
            ["Files:Provider"] = nameof(FileStorageProviderKind.AzureBlob),
            ["Files:SasExpiryMinutes"] = "15",
            ["Files:ScanTimeoutMinutes"] = "30"
        };

        await using var fileHarness = new IntegrationEndpointHarness(
            fixture,
            configureServices: services =>
            {
                services.AddSingleton<IHostEnvironment>(new TestingHostEnvironment());
                services.AddContractDialect<EdcSurveyEnvelopeV1Dialect>();
                var cfg = services.BuildServiceProvider().GetRequiredService<IConfiguration>();
                services.AddPublicFileStorage(cfg);
            },
            configurationOverrides: configOverrides);

        try
        {
            var uniqueId = IntegrationEndpointHarness.UniqueName("edc-files");
            var (contractYaml, refDataYaml) = EdcSurveyV1ContractBuilder.NonCcd()
                .WithContractId(uniqueId)
                .WithFilePolicy(enabled: true)
                .BuildPair();
            var policy = new SchemaValidationPolicy
            {
                DraftMergeStrategy = DraftMergeStrategy.KeyedArray
            }.WithAllowEmptyCatalogueTagWarnings();

            // Submit, sign off, and schedule contract with FilePolicy.Enabled = true
            (await fileHarness.Get<PostSubmitSchemaEndpoint>().HandleAsync(
                    HttpRequestBuilder.FromJson(new SubmitSchemaBodyDto(
                        OdcsYaml: contractYaml,
                        ValidationPolicy: policy,
                        ReferenceDataYaml: refDataYaml)),
                    uniqueId, 1, CancellationToken.None))
                .ShouldBeApiSuccess<SubmitSchemaResult>(StatusCodes.Status201Created);

            (await fileHarness.Get<PatchSignOffSchemaEndpoint>().HandleAsync(
                    HttpRequestBuilder.FromJson(new SignOffSchemaBodyDto("estates-lead@education.gov.uk")),
                    uniqueId, 1, CancellationToken.None))
                .ShouldHaveStatusCode(StatusCodes.Status200OK);

            (await fileHarness.Get<PatchScheduleSchemaEndpoint>().HandleAsync(
                    HttpRequestBuilder.FromJson(new ScheduleSchemaBodyDto(
                        EffectiveFromUtc: DateTimeOffset.UtcNow.AddMinutes(-1),
                        EffectiveToUtc: DateTimeOffset.UtcNow.AddDays(30))),
                    uniqueId, 1, CancellationToken.None))
                .ShouldHaveStatusCode(StatusCodes.Status200OK);

            var subId = await fileHarness.CreateDraftSubmissionAsync(uniqueId, 1);

            // Init file upload with a caller-generated UUIDv7 clientFileId matching the payload's evidenceId
            var clientFileId = Guid.CreateVersion7();
            var photoBytes = Encoding.UTF8.GetBytes("synthetic-jpeg-content-for-edc-manifest-check");
            var photoSha256 = Convert.ToHexStringLower(SHA256.HashData(photoBytes));

            var initRes = (await fileHarness.Get<PostInitSubmissionFileEndpoint>().HandleAsync(
                    HttpRequestBuilder.FromJson(new InitFileUploadBodyDto(
                        FileName: "raac-evidence.jpg",
                        ContentType: "image/jpeg",
                        SizeBytes: photoBytes.Length,
                        Category: "RAAC",
                        ClientFileId: clientFileId)),
                    subId, CancellationToken.None))
                .ShouldBeApiSuccess<InitFileUploadResult>(StatusCodes.Status202Accepted);
            initRes.File.FileId.Should().Be(clientFileId);

            // Build a valid minimal payload referencing that exact clientFileId + SHA-256 in /evidence[]
            var payload = StripServerHeaders(EdcSurveyV1PayloadBuilder.BuildMinimalPayload());
            var rootEntityId = payload["rootEntityId"]!.GetValue<string>();
            payload["evidence"] = new JsonArray
            {
                new JsonObject
                {
                    ["evidenceId"] = clientFileId.ToString("D"),
                    ["evidenceTag"] = "RAAC",
                    ["fileName"] = "raac-evidence.jpg",
                    ["mediaType"] = "image/jpeg",
                    ["sizeBytes"] = photoBytes.Length,
                    ["checksumSha256"] = photoSha256,
                    ["storageUri"] = $"blob://landing/{clientFileId:D}",
                    ["links"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["targetType"] = "entity",
                            ["targetId"] = rootEntityId
                        }
                    }
                }
            };

            (await fileHarness.Get<PutUpdateSubmissionEndpoint>().HandleAsync(
                    HttpRequestBuilder.FromRaw(payload.ToJsonString()),
                    subId, CancellationToken.None))
                .ShouldBeApiSuccess<UpdateSubmissionResult>(StatusCodes.Status200OK);

            // Act 1 — Finalise BEFORE upload/scan completes must fail with 409 Conflict (file still in-flight)
            var pendingFinalise = await fileHarness.Get<PostFinaliseSubmissionEndpoint>().HandleAsync(
                HttpRequestBuilder.Empty(), subId, CancellationToken.None);
            pendingFinalise.ShouldHaveStatusCode(StatusCodes.Status409Conflict);

            // Transition file envelope to Ready with matching SHA-256 and persist verified draft binary (simulating clean virus scan + triage)
            var fileStore = fileHarness.Get<ISubmissionFileStore>();
            using var photoStream = new MemoryStream(photoBytes);
            var payloadBlobName = (await fileStore.SaveContentAsync(
                subId, clientFileId, photoStream, "image/jpeg", photoSha256, CancellationToken.None)).ShouldSucceed();
            var existingRecord = (await fileStore.GetEnvelopeAsync(subId, clientFileId, CancellationToken.None)).ShouldSucceed()!;
            existingRecord.Envelope.MarkScanning(DateTimeOffset.UtcNow);
            existingRecord.Envelope.MarkPostProcessing(DateTimeOffset.UtcNow, "scan-etag", "defender-corr-1");
            existingRecord.Envelope.MarkReady(
                readyAtUtc: DateTimeOffset.UtcNow,
                actualSizeBytes: photoBytes.Length,
                detectedContentType: "image/jpeg",
                sha256: photoSha256,
                payloadContentBlobName: payloadBlobName);
            (await fileStore.SaveEnvelopeAsync(existingRecord.Envelope, existingRecord.ETag, CancellationToken.None)).ShouldSucceed();

            // Act 2 — Finalise AFTER file is Ready with matching SHA-256 must succeed
            var finaliseRes = (await fileHarness.Get<PostFinaliseSubmissionEndpoint>().HandleAsync(
                    HttpRequestBuilder.Empty(), subId, CancellationToken.None))
                .ShouldBeApiSuccess<FinaliseSubmissionResult>(StatusCodes.Status200OK);

            // Assert
            finaliseRes.Identifier.Should().Be("100000");
            finaliseRes.Status.Key.Should().Be(SubmissionLifecycleState.Finalised);
        }
        finally
        {
            await fixture.Client.GetBlobContainerClient(landingContainer).DeleteIfExistsAsync();
            await fixture.Client.GetBlobContainerClient(bookmarksContainer).DeleteIfExistsAsync();
        }
    }

    private sealed class TestingHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests.Integration";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private async Task IngestSignOffAndScheduleNonCcdAsync(string uniqueId)
    {
        var patchedYaml = EdcSurveyV1ContractBuilder.BuildNonCcdOdcsYaml(contractId: uniqueId);
        var refDataYaml = EdcSurveyV1ContractBuilder.NonCcdReferenceDataYaml;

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

        var ingestResult = (await _harness.Get<IngestDraftSchemaEvent>()
            .HandleAsync(odcsStream, odcsBlobPath, CancellationToken.None)).ShouldSucceed();

        ingestResult.SchemaName.Should().Be(uniqueId);
        ingestResult.Promoted.Should().BeTrue();

        (await _harness.Get<PatchSignOffSchemaEndpoint>().HandleAsync(
                HttpRequestBuilder.FromJson(new SignOffSchemaBodyDto("estates-lead@education.gov.uk")),
                uniqueId,
                1,
                CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status200OK);

        var scheduleDto = new ScheduleSchemaBodyDto(
            EffectiveFromUtc: DateTimeOffset.UtcNow.AddMinutes(-1),
            EffectiveToUtc: DateTimeOffset.UtcNow.AddDays(30));

        (await _harness.Get<PatchScheduleSchemaEndpoint>().HandleAsync(
                HttpRequestBuilder.FromJson(scheduleDto), uniqueId, 1, CancellationToken.None))
            .ShouldHaveStatusCode(StatusCodes.Status200OK);
    }

    private static JsonObject StripServerHeaders(JsonObject payloadNode)
    {
        payloadNode.Remove("submissionId");
        payloadNode.Remove("collectionId");
        payloadNode.Remove("contractId");
        payloadNode.Remove("contractVersion");
        payloadNode.Remove("schemaVersion");
        payloadNode.Remove("status");
        payloadNode.Remove("createdAt");
        payloadNode.Remove("submittedAt");
        payloadNode.Remove("submittedBy");
        return payloadNode;
    }
}
