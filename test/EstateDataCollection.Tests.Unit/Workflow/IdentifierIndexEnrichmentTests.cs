using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Application.UseCases.Submissions;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Persistence;
using EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Workflow;

public sealed class IdentifierIndexEnrichmentTests
{
    [Fact]
    public async Task UpdateSubmissionUseCase_Should_Upsert_Draft_Index_When_Identifier_Extracted()
    {
        // Arrange
        var submissionId = Guid.NewGuid();
        var session = SubmissionSession.Create("edc_payload", 1);

        var infra = Substitute.For<ISubmissionInfrastructure>();
        infra.GetSessionAsync(submissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));
        infra.SaveDraftPayloadAsync(submissionId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        const string schemaJson = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "required": ["establishment"],
          "properties": {
            "establishment": {
              "type": "object",
              "required": ["code"],
              "properties": { "code": { "type": "string" } }
            }
          }
        }
        """;

        var resolvedSchema = new ResolvedSchemaBuilder()
            .WithSchemaJson(schemaJson)
            .ConfigureMetadata(m => m
                .WithName("edc_payload")
                .WithSchema(schemaJson)
                .WithIdentifierConfig(new SchemaIdentifierConfig { Type = "EstCode", JsonPointer = "/establishment/code", Required = true })
                .WithValidationPolicy(new SchemaValidationPolicy
                {
                    Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
                    {
                        [WorkflowStepIds.CrossSubmissionEnrichment] = new(enabled: true)
                    }
                }))
            .Build();

        var registry = Substitute.For<ISchemaRegistry>();
        registry.GetExplicitSchemaAsync("edc_payload", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolvedSchema));

        var indexRepo = Substitute.For<IIdentifierIndexRepository>();
        indexRepo.UpsertEntryAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IdentifierIndexEntry>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var validationService = TestValidationFactory.CreatePayloadValidationService();
        var evaluationService = new SubmissionEvaluationService(infra, registry, validationService, TestValidationFactory.DefaultValidationOptions);
        var sut = new UpdateSubmissionUseCase(
            infra,
            evaluationService,
            identifierIndexRepository: indexRepo,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.UpdateSubmissionUseCase);
        var request = new UpdateSubmissionRequest(submissionId, """{"establishment":{"code":"SCH-42"}}""");

        // Act
        var result = (await sut.ExecuteAsync(request)).ShouldSucceed();

        // Assert
        result.IsSuccessful.Should().BeTrue();
        await indexRepo.Received(1).UpsertEntryAsync(
            "EstCode",
            "SCH-42",
            Arg.Is<IdentifierIndexEntry>(e =>
                e.SubmissionId == submissionId &&
                e.SchemaName == "edc_payload" &&
                e.SchemaVersion == 1 &&
                e.Status == SubmissionLifecycleState.Draft &&
                e.PayloadPath == $"{submissionId}/draft.json"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateSubmissionUseCase_When_CrossSubmissionEnrichment_Disabled_Should_Not_Write_IdentifierIndex()
    {
        // Arrange
        var submissionId = Guid.NewGuid();
        var session = SubmissionSession.Create("edc_payload", 1);

        var infra = Substitute.For<ISubmissionInfrastructure>();
        infra.GetSessionAsync(submissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));
        infra.SaveDraftPayloadAsync(submissionId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        const string schemaJson = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "required": ["establishment"],
          "properties": {
            "establishment": {
              "type": "object",
              "required": ["code"],
              "properties": { "code": { "type": "string" } }
            }
          }
        }
        """;

        var resolvedSchema = new ResolvedSchemaBuilder()
            .WithSchemaJson(schemaJson)
            .ConfigureMetadata(m => m
                .WithName("edc_payload")
                .WithSchema(schemaJson)
                .WithIdentifierConfig(new SchemaIdentifierConfig { Type = "EstCode", JsonPointer = "/establishment/code", Required = true }))
            .Build();

        var registry = Substitute.For<ISchemaRegistry>();
        registry.GetExplicitSchemaAsync("edc_payload", 1, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolvedSchema));

        var indexRepo = Substitute.For<IIdentifierIndexRepository>();
        var validationService = TestValidationFactory.CreatePayloadValidationService();
        var evaluationService = new SubmissionEvaluationService(infra, registry, validationService, TestValidationFactory.DefaultValidationOptions);
        var sut = new UpdateSubmissionUseCase(
            infra,
            evaluationService,
            identifierIndexRepository: indexRepo,
            TestValidationFactory.DefaultValidationOptions,
            TestValidationFactory.DefaultContractGroupOptions,
            TestInstrumentation.UpdateSubmissionUseCase);
        var request = new UpdateSubmissionRequest(submissionId, """{"establishment":{"code":"SCH-42"}}""");

        // Act
        var result = (await sut.ExecuteAsync(request)).ShouldSucceed();

        // Assert
        result.IsSuccessful.Should().BeTrue();
        await indexRepo.DidNotReceive().UpsertEntryAsync(
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<IdentifierIndexEntry>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PromoteToProcessedAsync_Should_Upsert_Finalised_Index_With_BundlePrefix()
    {
        // Arrange
        var submissionId = Guid.NewGuid();
        var blobServiceClient = Substitute.For<Azure.Storage.Blobs.BlobServiceClient>();
        var payloadContainer = Substitute.For<Azure.Storage.Blobs.BlobContainerClient>();
        var processedContainer = Substitute.For<Azure.Storage.Blobs.BlobContainerClient>();
        var draftBlob = Substitute.For<Azure.Storage.Blobs.BlobClient>();
        var sessionBlob = Substitute.For<Azure.Storage.Blobs.BlobClient>();
        var processedBlob = Substitute.For<Azure.Storage.Blobs.BlobClient>();

        draftBlob.ExistsAsync(Arg.Any<CancellationToken>())
            .Returns(Azure.Response.FromValue(true, Substitute.For<Azure.Response>()));
        draftBlob.DownloadContentAsync(Arg.Any<CancellationToken>())
            .Returns(Azure.Response.FromValue(
                Azure.Storage.Blobs.Models.BlobsModelFactory.BlobDownloadResult(BinaryData.FromString("""{"urn":104521}""")),
                Substitute.For<Azure.Response>()));
        sessionBlob.ExistsAsync(Arg.Any<CancellationToken>())
            .Returns(Azure.Response.FromValue(false, Substitute.For<Azure.Response>()));
        processedBlob.Uri.Returns(new Uri($"https://storage.local/processed/urn=104521/schema=edc/v=1/{submissionId}/payload.json"));

        blobServiceClient.GetBlobContainerClient("payloads").Returns(payloadContainer);
        blobServiceClient.GetBlobContainerClient("processed").Returns(processedContainer);
        payloadContainer.GetBlobClient($"{submissionId}/draft.json").Returns(draftBlob);
        payloadContainer.GetBlobClient($"{submissionId}/session.json").Returns(sessionBlob);
        processedContainer.GetBlobClient(Arg.Any<string>()).Returns(processedBlob);

        var indexRepo = Substitute.For<IIdentifierIndexRepository>();
        indexRepo.UpsertEntryAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IdentifierIndexEntry>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var infra = new BlobSubmissionInfrastructure(
            blobServiceClient,
            Options.Create(new BlobSubmissionRepositoryOptions()),
            identifierIndexRepository: indexRepo,
            instrumentation: TestInstrumentation.BlobSubmissionInfrastructure,
            validationOptions: TestValidationFactory.DefaultValidationOptions);

        // Act
        await infra.PromoteToProcessedAsync(submissionId, "URN", "104521", "edc", 1, updateIdentifierIndex: true);

        // Assert
        var expectedPrefix = $"urn=104521/schema=edc/v=1/{submissionId}/";
        await indexRepo.Received(1).UpsertEntryAsync(
            "URN",
            "104521",
            Arg.Is<IdentifierIndexEntry>(e =>
                e.SubmissionId == submissionId &&
                e.SchemaName == "edc" &&
                e.SchemaVersion == 1 &&
                e.Status == SubmissionLifecycleState.Finalised &&
                e.PayloadPath == $"{expectedPrefix}payload.json" &&
                e.ProcessedBundlePrefix == expectedPrefix),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PromoteToProcessedAsync_ByDefault_Should_Not_Write_IdentifierIndex()
    {
        // Arrange
        var submissionId = Guid.NewGuid();
        var blobServiceClient = Substitute.For<Azure.Storage.Blobs.BlobServiceClient>();
        var payloadContainer = Substitute.For<Azure.Storage.Blobs.BlobContainerClient>();
        var processedContainer = Substitute.For<Azure.Storage.Blobs.BlobContainerClient>();
        var draftBlob = Substitute.For<Azure.Storage.Blobs.BlobClient>();
        var sessionBlob = Substitute.For<Azure.Storage.Blobs.BlobClient>();
        var processedBlob = Substitute.For<Azure.Storage.Blobs.BlobClient>();

        draftBlob.ExistsAsync(Arg.Any<CancellationToken>())
            .Returns(Azure.Response.FromValue(true, Substitute.For<Azure.Response>()));
        draftBlob.DownloadContentAsync(Arg.Any<CancellationToken>())
            .Returns(Azure.Response.FromValue(
                Azure.Storage.Blobs.Models.BlobsModelFactory.BlobDownloadResult(BinaryData.FromString("""{"urn":104521}""")),
                Substitute.For<Azure.Response>()));
        sessionBlob.ExistsAsync(Arg.Any<CancellationToken>())
            .Returns(Azure.Response.FromValue(false, Substitute.For<Azure.Response>()));
        processedBlob.Uri.Returns(new Uri($"https://storage.local/processed/urn=104521/schema=edc/v=1/{submissionId}/payload.json"));

        blobServiceClient.GetBlobContainerClient("payloads").Returns(payloadContainer);
        blobServiceClient.GetBlobContainerClient("processed").Returns(processedContainer);
        payloadContainer.GetBlobClient($"{submissionId}/draft.json").Returns(draftBlob);
        payloadContainer.GetBlobClient($"{submissionId}/session.json").Returns(sessionBlob);
        processedContainer.GetBlobClient(Arg.Any<string>()).Returns(processedBlob);

        var indexRepo = Substitute.For<IIdentifierIndexRepository>();

        var infra = new BlobSubmissionInfrastructure(
            blobServiceClient,
            Options.Create(new BlobSubmissionRepositoryOptions()),
            identifierIndexRepository: indexRepo,
            instrumentation: TestInstrumentation.BlobSubmissionInfrastructure,
            validationOptions: TestValidationFactory.DefaultValidationOptions);

        // Act
        await infra.PromoteToProcessedAsync(submissionId, "URN", "104521", "edc", 1);

        // Assert
        await indexRepo.DidNotReceive().UpsertEntryAsync(
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<IdentifierIndexEntry>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReadSiblingPayloadAsync_When_BundlePayload_Missing_Should_Fallback_To_Recorded_PayloadPath()
    {
        // Arrange
        var submissionId = Guid.NewGuid();
        var bundlePrefix = $"urn=104521/schema=edc/v=1/{submissionId}/";
        var legacyPayloadPath = $"urn=104521/schema=edc/v=1/{submissionId}.json";

        var blobServiceClient = Substitute.For<Azure.Storage.Blobs.BlobServiceClient>();
        var processedContainer = Substitute.For<Azure.Storage.Blobs.BlobContainerClient>();
        var missingBundleBlob = Substitute.For<Azure.Storage.Blobs.BlobClient>();
        var legacyPayloadBlob = Substitute.For<Azure.Storage.Blobs.BlobClient>();

        processedContainer.ExistsAsync(Arg.Any<CancellationToken>())
            .Returns(Azure.Response.FromValue(true, Substitute.For<Azure.Response>()));
        missingBundleBlob.ExistsAsync(Arg.Any<CancellationToken>())
            .Returns(Azure.Response.FromValue(false, Substitute.For<Azure.Response>()));
        legacyPayloadBlob.ExistsAsync(Arg.Any<CancellationToken>())
            .Returns(Azure.Response.FromValue(true, Substitute.For<Azure.Response>()));
        legacyPayloadBlob.DownloadContentAsync(Arg.Any<CancellationToken>())
            .Returns(Azure.Response.FromValue(
                Azure.Storage.Blobs.Models.BlobsModelFactory.BlobDownloadResult(BinaryData.FromString("""{"urn":104521,"source":"legacy"}""")),
                Substitute.For<Azure.Response>()));

        blobServiceClient.GetBlobContainerClient("processed").Returns(processedContainer);
        processedContainer.GetBlobClient($"{bundlePrefix}payload.json").Returns(missingBundleBlob);
        processedContainer.GetBlobClient(legacyPayloadPath).Returns(legacyPayloadBlob);

        var repo = new BlobIdentifierIndexRepository(
            blobServiceClient,
            Options.Create(new BlobSubmissionRepositoryOptions()));

        var entry = new IdentifierIndexEntry(
            SubmissionId: submissionId,
            SchemaName: "edc",
            SchemaVersion: 1,
            Status: SubmissionLifecycleState.Finalised,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            PayloadPath: legacyPayloadPath,
            ProcessedBundlePrefix: bundlePrefix);

        // Act
        var payload = (await repo.ReadSiblingPayloadAsync(entry)).ShouldSucceed();

        // Assert
        payload.Should().Be("""{"urn":104521,"source":"legacy"}""");
    }
}
