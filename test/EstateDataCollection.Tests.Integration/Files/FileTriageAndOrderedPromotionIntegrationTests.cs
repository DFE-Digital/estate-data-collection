using System.Text;
using AwesomeAssertions;
using Azure.Storage.Blobs;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.UseCases.Files.HandleFileScanVerdict;
using EstateDataCollection.Application.UseCases.Files.MarkFileScanning;
using EstateDataCollection.Application.Workflow.Bookmarks;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Providers;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Files;
using EstateDataCollection.Infrastructure.Files.Inspectors;
using EstateDataCollection.Infrastructure.Files.Validators;
using EstateDataCollection.Infrastructure.Persistence;
using EstateDataCollection.Infrastructure.Persistence.Files;
using EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;
using EstateDataCollection.Infrastructure.Workflow.Bookmarks;
using EstateDataCollection.Infrastructure.Workflow.Pipelines;
using EstateDataCollection.Tests.Integration.Fixtures;
using Json.Schema;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Integration.Files;

[Collection("AzuriteCollection")]
public sealed class FileTriageAndOrderedPromotionIntegrationTests(AzuriteFixture fixture)
{
    private sealed class DevHostEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests.Integration";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Fact]
    public async Task EndToEnd_Clean_And_Malicious_Triage_Then_Strict_Ordered_Promotion_And_O1_Query_Summary()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var payloadContainerName = $"payloads-{suffix}";
        var processedContainerName = $"processed-{suffix}";
        var orgsContainerName = $"organisations-{suffix}";
        var bookmarksContainerName = $"bookmarks-{suffix}";
        var landingContainerName = $"landing-{suffix}";
        var quarantineContainerName = $"quarantine-{suffix}";

        var blobOpts = Options.Create(new BlobSubmissionRepositoryOptions
        {
            PayloadContainerName = payloadContainerName,
            ProcessedContainerName = processedContainerName,
            OrganisationsContainerName = orgsContainerName,
            WorkflowBookmarksContainerName = bookmarksContainerName
        });

        var landingOpts = Options.Create(new LandingBlobStorageOptions
        {
            ConnectionString = fixture.ConnectionString,
            ContainerName = landingContainerName,
            QuarantineContainerName = quarantineContainerName
        });

        var fileOpts = Options.Create(new FileManagementOptions
        {
            Provider = FileStorageProviderKind.AzureBlob,
            IncludeRejectedMentionsInManifest = true
        });

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:LandingBlobStorage"] = fixture.ConnectionString
            })
            .Build();

        var devEnv = new DevHostEnv();
        var landingValidator = new LandingBlobStorageOptionsValidator(config, fileOpts, devEnv);
        var landingProvider = new LandingBlobServiceClientProvider(config, landingOpts, landingValidator, devEnv);
        var landingStore = new BlobLandingBlobStore(
            landingProvider,
            landingOpts,
            new BlobLandingBlobStoreInstrumentation(NullLogger<BlobLandingBlobStore>.Instance));

        var blobServiceClient = new BlobServiceClient(
            fixture.ConnectionString,
            new BlobClientOptions(BlobClientOptions.ServiceVersion.V2025_11_05));

        var fileStore = new BlobSubmissionFileStore(
            blobServiceClient,
            blobOpts,
            new BlobSubmissionFileStoreInstrumentation(NullLogger<BlobSubmissionFileStore>.Instance));

        var flagStore = new BlobOrganisationSecurityFlagStore(
            blobServiceClient,
            blobOpts,
            new BlobOrganisationSecurityFlagStoreInstrumentation(NullLogger<BlobOrganisationSecurityFlagStore>.Instance));

        var bookmarkStore = new BlobWorkflowBookmarkStore(
            blobServiceClient,
            blobOpts,
            new BlobWorkflowBookmarkStoreInstrumentation(NullLogger<BlobWorkflowBookmarkStore>.Instance));

        var subInfra = new BlobSubmissionInfrastructure(
            blobServiceClient,
            blobOpts,
            NullIdentifierIndexRepository.Instance,
            new BlobSubmissionInfrastructureInstrumentation(NullLogger<BlobSubmissionInfrastructure>.Instance),
            Options.Create(new ValidationOptions()),
            fileStore,
            fileOpts);

        var queryRepo = new BlobSubmissionQueryRepository(
            blobServiceClient,
            blobOpts,
            new BlobSubmissionQueryRepositoryInstrumentation(NullLogger<BlobSubmissionQueryRepository>.Instance));

        // Ensure ephemeral containers exist
        await blobServiceClient.GetBlobContainerClient(payloadContainerName).CreateIfNotExistsAsync();
        await blobServiceClient.GetBlobContainerClient(processedContainerName).CreateIfNotExistsAsync();
        var landingContainer = blobServiceClient.GetBlobContainerClient(landingContainerName);
        await landingContainer.CreateIfNotExistsAsync();

        // 1. Create Draft submission + draft payload
        var session = SubmissionSession.Create("edc_e2e", 1);
        (await subInfra.CreateSessionAsync(session)).IsSuccess.Should().BeTrue();
        (await subInfra.SaveDraftPayloadAsync(session.SubmissionId, """{"urn":104521}""")).IsSuccess.Should().BeTrue();

        var rawSchema = """{"type":"object","properties":{"urn":{"type":"integer"}}}""";
        var schemaMeta = SchemaMetadata.CreateDraft("edc_e2e", 1, rawSchema, filePolicy: new SchemaFilePolicy { Enabled = true });
        var resolvedSchema = new ResolvedSchema(schemaMeta, JsonSchema.FromText(rawSchema));

        var evalService = Substitute.For<ISubmissionEvaluationService>();
        evalService.ResolveSchemaForSessionAsync(Arg.Any<SubmissionSession>(), Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolvedSchema));

        var processInstrumentation = new ProcessExecutionInstrumentation(NullLogger<ProcessExecutionInstrumentation>.Instance);
        var validatorCoord = new FileValidatorCoordinator([
            new MagicByteFileValidator(),
            new OoxmlMacroFileValidator(),
            new PdfHeaderFileValidator(),
            new CsvEncodingFileValidator(),
            new CadGisHeaderFileValidator()
        ]);
        var inspectorCoord = new FileInspectorCoordinator([new ImageFileInspector(), new PdfFileInspector()]);

        var triageSteps = new IWorkflowStep[]
        {
            new FileStreamIntegrityWorkflowStep(landingStore),
            new FileContentValidationWorkflowStep(validatorCoord),
            new FileMetadataInspectionWorkflowStep(inspectorCoord),
            new FileMaliciousQuarantineWorkflowStep(landingStore),
            new FileLandingCleanupWorkflowStep(landingStore),
            new OrgSecurityFlagRecordingWorkflowStep(flagStore)
        };
        var builtIns = new IBuiltInPipeline[]
        {
            new FileCleanTriagePipeline(),
            new FileMaliciousTriagePipeline(),
            new FileScanFailedTriagePipeline()
        };
        var registry = new PipelineRegistry([new BuiltInWorkflowDefinitionProvider(builtIns)]);
        var dispatcher = new PipelineDispatcher(
            registry,
            new WorkflowRunner(triageSteps, registry, processInstrumentation),
            NullPipelineQueue.Instance,
            Options.Create(new ContractGroupOptions()),
            processInstrumentation,
            bookmarkStore: bookmarkStore);

        var verdictUseCase = new HandleFileScanVerdictUseCase(
            subInfra, evalService, fileStore, landingStore, dispatcher, bookmarkStore,
            Options.Create(new ValidationOptions()), fileOpts,
            new HandleFileScanVerdictUseCaseInstrumentation(NullLogger<HandleFileScanVerdictUseCase>.Instance));

        var markScanningUseCase = new MarkFileScanningUseCase(
            subInfra, fileStore, landingStore,
            new MarkFileScanningUseCaseInstrumentation(NullLogger<MarkFileScanningUseCase>.Instance));

        // 2. Upload clean PDF directly to Landing (simulate out-of-order Defender Clean verdict BEFORE BlobCreated)
        var now = DateTimeOffset.UtcNow;
        var cleanPdfBytes = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF\n");
        var cleanEnv = SubmissionFileEnvelope.Create(
            session.SubmissionId, "so-e2e", "evidence.pdf", "evidence.pdf", ".pdf",
            "application/pdf", cleanPdfBytes.Length, now, now.AddMinutes(15),
            landingStore.BuildLandingBlobName(session.SubmissionId, Guid.CreateVersion7()));
        cleanEnv = SubmissionFileEnvelope.Create(
            session.SubmissionId, "so-e2e", "evidence.pdf", "evidence.pdf", ".pdf",
            "application/pdf", cleanPdfBytes.Length, now, now.AddMinutes(15),
            landingStore.BuildLandingBlobName(session.SubmissionId, cleanEnv.FileId),
            fileId: cleanEnv.FileId);

        (await fileStore.SaveEnvelopeAsync(cleanEnv)).IsSuccess.Should().BeTrue();
        var cleanLandingBlob = landingContainer.GetBlobClient(cleanEnv.LandingBlobName!);
        var cleanUpload = await cleanLandingBlob.UploadAsync(new MemoryStream(cleanPdfBytes));

        // Defender Clean verdict arrives BEFORE BlobCreated
        var cleanVerdict = await verdictUseCase.ExecuteAsync(new HandleFileScanVerdictRequest(
            session.SubmissionId, cleanEnv.FileId, cleanEnv.LandingBlobName!,
            FileScanVerdict.Clean, ScannedETag: cleanUpload.Value.ETag.ToString(), DefenderCorrelationId: "def-clean-1"));
        cleanVerdict.IsSuccess.Should().BeTrue();
        cleanVerdict.Value.FinalStatus.Should().Be(SubmissionFileStatus.Ready);

        // Late BlobCreated is an idempotent no-op
        var lateBlobCreated = await markScanningUseCase.ExecuteAsync(new MarkFileScanningRequest(
            session.SubmissionId, cleanEnv.FileId, cleanEnv.LandingBlobName!));
        lateBlobCreated.IsSuccess.Should().BeTrue();
        lateBlobCreated.Value.TransitionedToScanning.Should().BeFalse();

        // Landing blob was deleted, Core content exists
        (await landingStore.LandingBlobExistsAsync(cleanEnv.LandingBlobName!)).Value.Should().BeFalse();
        (await fileStore.ContentExistsAsync(session.SubmissionId, cleanEnv.FileId)).Value.Should().BeTrue();

        // 3. Upload simulated EICAR malicious file -> quarantined, landing deleted, org security flag + summary written
        var eicarBytes = Encoding.ASCII.GetBytes("X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*");
        var malFileId = Guid.CreateVersion7();
        var malEnv = SubmissionFileEnvelope.Create(
            session.SubmissionId, "so-e2e", "bad.pdf", "bad.pdf", ".pdf",
            "application/pdf", eicarBytes.Length, now, now.AddMinutes(15),
            landingStore.BuildLandingBlobName(session.SubmissionId, malFileId),
            fileId: malFileId);
        (await fileStore.SaveEnvelopeAsync(malEnv)).IsSuccess.Should().BeTrue();
        await landingContainer.GetBlobClient(malEnv.LandingBlobName!).UploadAsync(new MemoryStream(eicarBytes));

        var malVerdict = await verdictUseCase.ExecuteAsync(new HandleFileScanVerdictRequest(
            session.SubmissionId, malEnv.FileId, malEnv.LandingBlobName!,
            FileScanVerdict.Malicious, DefenderCorrelationId: "def-eicar-1", MalwareNames: ["EICAR-Test-File"]));
        malVerdict.IsSuccess.Should().BeTrue();
        malVerdict.Value.FinalStatus.Should().Be(SubmissionFileStatus.Unsafe);
        (await landingStore.LandingBlobExistsAsync(malEnv.LandingBlobName!)).Value.Should().BeFalse();

        var orgSummary = await flagStore.GetSummaryAsync("so-e2e");
        orgSummary.IsSuccess.Should().BeTrue();
        orgSummary.Value.Should().NotBeNull();
        orgSummary.Value!.TotalIncidents.Should().Be(1);
        orgSummary.Value.RecentMalwareNames.Should().Contain("EICAR-Test-File");

        // Verify quarantine blob exists
        var quarantineContainer = blobServiceClient.GetBlobContainerClient(quarantineContainerName);
        var expectedQuarantineBlob = $"so-e2e/{session.SubmissionId}/{malEnv.FileId}";
        (await quarantineContainer.GetBlobClient(expectedQuarantineBlob).ExistsAsync()).Value.Should().BeTrue();

        // 4. O(1) Admin query repository surfaces file counts & unsafe badge directly from files/meta/* metadata
        var listRes = await queryRepo.ListSubmissionsAsync();
        listRes.IsSuccess.Should().BeTrue();
        var subSummary = listRes.Value.Single(s => s.SubmissionId == session.SubmissionId);
        subSummary.FileCount.Should().Be(2);
        subSummary.UnsafeOrFailedFileCount.Should().Be(1);

        // 5. Strict Ordered Promotion -> processed/{bundlePrefix}files/*, manifest.json, session.json, payload.json LAST
        var promoteRes = await subInfra.PromoteToProcessedAsync(
            session.SubmissionId, "URN", "104521", "edc_e2e", 1);
        promoteRes.IsSuccess.Should().BeTrue();

        var reloadedSession = (await subInfra.GetSessionAsync(session.SubmissionId)).Value;
        reloadedSession.IsFinalised.Should().BeTrue();
        reloadedSession.ProcessedBundlePrefix.Should().NotBeNullOrWhiteSpace();

        var processedContainer = blobServiceClient.GetBlobContainerClient(processedContainerName);
        var payloadBlob = processedContainer.GetBlobClient($"{reloadedSession.ProcessedBundlePrefix}payload.json");
        var payloadProps = await payloadBlob.GetPropertiesAsync();
        payloadProps.Value.Metadata["has_attachments"].Should().Be("true");
        payloadProps.Value.Metadata["attachment_count"].Should().Be("1");
        payloadProps.Value.Metadata.Should().ContainKey("manifest_blob_path");

        // Manifest contains clean promoted file + redacted unsafe mention (zero malware names)
        var manifest = (await fileStore.ReadManifestAsync(reloadedSession.ProcessedBundlePrefix!)).Value;
        manifest.Should().NotBeNull();
        manifest!.Files.Should().ContainSingle(f => f.FileId == cleanEnv.FileId && !string.IsNullOrWhiteSpace(f.Sha256));
        manifest.RejectedFiles.Should().ContainSingle(r => r.FileId == malEnv.FileId && r.Status == SubmissionFileStatus.Unsafe);

        // Promoted envelope transitioned to Promoted
        var promotedEnv = (await fileStore.GetEnvelopeAsync(session.SubmissionId, cleanEnv.FileId)).Value!.Envelope;
        promotedEnv.Status.Should().Be(SubmissionFileStatus.Promoted);
        promotedEnv.BinaryState.Should().Be(FileBinaryState.Promoted);

        // Cleanup ephemeral containers
        foreach (var cName in new[] { payloadContainerName, processedContainerName, orgsContainerName, bookmarksContainerName, landingContainerName, quarantineContainerName })
        {
            await blobServiceClient.GetBlobContainerClient(cName).DeleteIfExistsAsync();
        }
    }
}
