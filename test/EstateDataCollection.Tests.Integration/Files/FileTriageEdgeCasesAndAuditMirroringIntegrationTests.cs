using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.UseCases.Files.DeleteSubmissionFile;
using EstateDataCollection.Application.UseCases.Files.HandleFileScanVerdict;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Providers;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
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
public sealed class FileTriageEdgeCasesAndAuditMirroringIntegrationTests(AzuriteFixture fixture)
{
    private static readonly JsonSerializerOptions AuditJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed class DevHostEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests.Integration";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed record TestHarness(
        BlobServiceClient BlobServiceClient,
        IReadOnlyList<string> ContainerNames,
        string PayloadContainerName,
        string ProcessedContainerName,
        string LandingContainerName,
        string QuarantineContainerName,
        BlobSubmissionInfrastructure SubInfra,
        BlobSubmissionAuditStore AuditStore,
        BlobSubmissionFileStore FileStore,
        BlobLandingBlobStore LandingStore,
        BlobOrganisationSecurityFlagStore FlagStore,
        BlobWorkflowBookmarkStore BookmarkStore,
        DeleteSubmissionFileUseCase DeleteUseCase,
        HandleFileScanVerdictUseCase VerdictUseCase) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            foreach (var containerName in ContainerNames)
            {
                try
                {
                    await BlobServiceClient.GetBlobContainerClient(containerName).DeleteIfExistsAsync();
                }
                catch
                {
                    // Best-effort ephemeral container cleanup
                }
            }
        }
    }

    private async Task<TestHarness> CreateHarnessAsync()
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

        var auditStore = new BlobSubmissionAuditStore(
            blobServiceClient,
            blobOpts,
            new BlobSubmissionAuditStoreInstrumentation(NullLogger<BlobSubmissionAuditStore>.Instance));

        var subInfra = new BlobSubmissionInfrastructure(
            blobServiceClient,
            blobOpts,
            NullIdentifierIndexRepository.Instance,
            new BlobSubmissionInfrastructureInstrumentation(NullLogger<BlobSubmissionInfrastructure>.Instance),
            Options.Create(new ValidationOptions()),
            fileStore,
            fileOpts);

        await blobServiceClient.GetBlobContainerClient(payloadContainerName).CreateIfNotExistsAsync();
        await blobServiceClient.GetBlobContainerClient(processedContainerName).CreateIfNotExistsAsync();
        await blobServiceClient.GetBlobContainerClient(landingContainerName).CreateIfNotExistsAsync();

        var rawSchema = """{"type":"object","properties":{"urn":{"type":"integer"}}}""";
        var schemaMeta = SchemaMetadata.CreateDraft("edc_edge", 1, rawSchema, filePolicy: new SchemaFilePolicy { Enabled = true });
        var resolvedSchema = new ResolvedSchema(schemaMeta, JsonSchema.FromText(rawSchema));

        var evalService = Substitute.For<ISubmissionEvaluationService>();
        evalService.ResolveSchemaForSessionAsync(Arg.Any<SubmissionSession>(), Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolvedSchema));
        evalService.BuildAuditIdentifier(Arg.Any<SubmissionSession>())
            .Returns((SubmissionAuditIdentifier?)null);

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

        var deleteUseCase = new DeleteSubmissionFileUseCase(
            subInfra,
            evalService,
            fileStore,
            landingStore,
            bookmarkStore,
            fileOpts,
            new DeleteSubmissionFileUseCaseInstrumentation(NullLogger<DeleteSubmissionFileUseCase>.Instance));

        var verdictUseCase = new HandleFileScanVerdictUseCase(
            subInfra,
            evalService,
            fileStore,
            landingStore,
            dispatcher,
            bookmarkStore,
            Options.Create(new ValidationOptions()),
            fileOpts,
            new HandleFileScanVerdictUseCaseInstrumentation(NullLogger<HandleFileScanVerdictUseCase>.Instance));

        return new TestHarness(
            BlobServiceClient: blobServiceClient,
            ContainerNames:
            [
                payloadContainerName,
                processedContainerName,
                orgsContainerName,
                bookmarksContainerName,
                landingContainerName,
                quarantineContainerName
            ],
            PayloadContainerName: payloadContainerName,
            ProcessedContainerName: processedContainerName,
            LandingContainerName: landingContainerName,
            QuarantineContainerName: quarantineContainerName,
            SubInfra: subInfra,
            AuditStore: auditStore,
            FileStore: fileStore,
            LandingStore: landingStore,
            FlagStore: flagStore,
            BookmarkStore: bookmarkStore,
            DeleteUseCase: deleteUseCase,
            VerdictUseCase: verdictUseCase);
    }

    [Fact]
    public async Task Concurrent_Delete_Should_Cancel_Bookmark_And_Late_Clean_Verdict_Should_Never_Resurrect_File()
    {
        await using var harness = await CreateHarnessAsync();
        var now = DateTimeOffset.UtcNow;

        var session = SubmissionSession.Create("edc_edge", 1);
        (await harness.SubInfra.CreateSessionAsync(session)).IsSuccess.Should().BeTrue();

        var fileId = Guid.CreateVersion7();
        var pdfBytes = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF\n");
        var landingBlobName = harness.LandingStore.BuildLandingBlobName(session.SubmissionId, fileId);

        var envelope = SubmissionFileEnvelope.Create(
            session.SubmissionId, "so-delete-clean", "report.pdf", "report.pdf", ".pdf",
            "application/pdf", pdfBytes.Length, now, now.AddMinutes(15), landingBlobName, fileId: fileId);
        (await harness.FileStore.SaveEnvelopeAsync(envelope)).IsSuccess.Should().BeTrue();

        var landingContainer = harness.BlobServiceClient.GetBlobContainerClient(harness.LandingContainerName);
        var upload = await landingContainer.GetBlobClient(landingBlobName).UploadAsync(new MemoryStream(pdfBytes));

        var bookmark = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.CreateVersion7(),
            OriginTraceId = "0123456789abcdef0123456789abcdef",
            PipelineName = PipelineNames.FileUploadPreflight,
            SuspendedAtStepId = WorkflowStepIds.FileAwaitExternalScan,
            WaitingForEvent = "FileScanVerdictReceived",
            CorrelationKey = fileId.ToString(),
            EntityType = "SubmissionFile",
            EntityRef = new Dictionary<string, string>
            {
                ["submissionId"] = session.SubmissionId.ToString(),
                ["fileId"] = fileId.ToString()
            },
            SuspendedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(15),
            Status = WorkflowBookmarkStatus.Suspended,
            UpdatedAtUtc = now
        };
        (await harness.BookmarkStore.SaveAsync(bookmark)).IsSuccess.Should().BeTrue();

        // Caller deletes the pending file while upload/scan is in flight
        var deleteResult = await harness.DeleteUseCase.ExecuteAsync(
            new DeleteSubmissionFileRequest(session.SubmissionId, fileId));
        deleteResult.IsSuccess.Should().BeTrue();
        deleteResult.Value.BinaryDeleted.Should().BeTrue();
        deleteResult.Value.File.Status.Key.Should().Be(SubmissionFileStatus.Deleted);

        // Suspended bookmark transitioned to Cancelled and Landing blob removed
        var cancelledBookmark = await harness.BookmarkStore.GetAsync(PipelineNames.FileUploadPreflight, fileId.ToString());
        cancelledBookmark.IsSuccess.Should().BeTrue();
        cancelledBookmark.Value.Should().NotBeNull();
        cancelledBookmark.Value!.Bookmark.Status.Should().Be(WorkflowBookmarkStatus.Cancelled);
        (await harness.LandingStore.LandingBlobExistsAsync(landingBlobName)).Value.Should().BeFalse();

        // Simulate late/race Landing re-upload + Defender Clean verdict arriving after DELETE
        await landingContainer.GetBlobClient(landingBlobName).UploadAsync(new MemoryStream(pdfBytes), overwrite: true);
        var lateCleanVerdict = await harness.VerdictUseCase.ExecuteAsync(new HandleFileScanVerdictRequest(
            session.SubmissionId,
            fileId,
            landingBlobName,
            FileScanVerdict.Clean,
            ScannedETag: upload.Value.ETag.ToString(),
            DefenderCorrelationId: "def-clean-late-1"));

        lateCleanVerdict.IsSuccess.Should().BeTrue();
        lateCleanVerdict.Value.WasIdempotentNoOp.Should().BeTrue();
        lateCleanVerdict.Value.FinalStatus.Should().Be(SubmissionFileStatus.Deleted);

        // Envelope remains Deleted, Core content was NEVER created, and Landing blob was cleaned up
        var reloadedEnvelope = (await harness.FileStore.GetEnvelopeAsync(session.SubmissionId, fileId)).Value!.Envelope;
        reloadedEnvelope.Status.Should().Be(SubmissionFileStatus.Deleted);
        (await harness.FileStore.ContentExistsAsync(session.SubmissionId, fileId)).Value.Should().BeFalse();
        (await harness.LandingStore.LandingBlobExistsAsync(landingBlobName)).Value.Should().BeFalse();

        var postVerdictBookmark = await harness.BookmarkStore.GetAsync(PipelineNames.FileUploadPreflight, fileId.ToString());
        postVerdictBookmark.Value!.Bookmark.Status.Should().Be(WorkflowBookmarkStatus.Cancelled);
    }

    [Fact]
    public async Task Delete_Before_Malicious_Verdict_Should_Preserve_Deleted_While_Quarantining_Cleaning_And_Flagging_Org()
    {
        await using var harness = await CreateHarnessAsync();
        var now = DateTimeOffset.UtcNow;

        var session = SubmissionSession.Create("edc_edge", 1);
        (await harness.SubInfra.CreateSessionAsync(session)).IsSuccess.Should().BeTrue();

        var fileId = Guid.CreateVersion7();
        var eicarBytes = Encoding.ASCII.GetBytes("X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*");
        var landingBlobName = harness.LandingStore.BuildLandingBlobName(session.SubmissionId, fileId);

        var envelope = SubmissionFileEnvelope.Create(
            session.SubmissionId, "so-delete-mal", "bad.pdf", "bad.pdf", ".pdf",
            "application/pdf", eicarBytes.Length, now, now.AddMinutes(15), landingBlobName, fileId: fileId);
        (await harness.FileStore.SaveEnvelopeAsync(envelope)).IsSuccess.Should().BeTrue();

        // Caller deletes before the malicious blob arrives / before Defender finishes
        var deleteResult = await harness.DeleteUseCase.ExecuteAsync(
            new DeleteSubmissionFileRequest(session.SubmissionId, fileId));
        deleteResult.IsSuccess.Should().BeTrue();
        deleteResult.Value.File.Status.Key.Should().Be(SubmissionFileStatus.Deleted);

        // Race upload exists in Landing when Defender reports Malicious
        var landingContainer = harness.BlobServiceClient.GetBlobContainerClient(harness.LandingContainerName);
        await landingContainer.GetBlobClient(landingBlobName).UploadAsync(new MemoryStream(eicarBytes), overwrite: true);

        var malVerdict = await harness.VerdictUseCase.ExecuteAsync(new HandleFileScanVerdictRequest(
            session.SubmissionId,
            fileId,
            landingBlobName,
            FileScanVerdict.Malicious,
            DefenderCorrelationId: "def-mal-deleted-1",
            MalwareNames: ["EICAR-Test-File"]));

        malVerdict.IsSuccess.Should().BeTrue();
        malVerdict.Value.FinalStatus.Should().Be(SubmissionFileStatus.Deleted);

        // Deleted status preserved, Landing cleaned, Quarantine written, and Org Security Flag recorded
        var reloadedEnvelope = (await harness.FileStore.GetEnvelopeAsync(session.SubmissionId, fileId)).Value!.Envelope;
        reloadedEnvelope.Status.Should().Be(SubmissionFileStatus.Deleted);
        (await harness.LandingStore.LandingBlobExistsAsync(landingBlobName)).Value.Should().BeFalse();

        var quarantineContainer = harness.BlobServiceClient.GetBlobContainerClient(harness.QuarantineContainerName);
        var expectedQuarantineBlob = $"so-delete-mal/{session.SubmissionId}/{fileId}";
        (await quarantineContainer.GetBlobClient(expectedQuarantineBlob).ExistsAsync()).Value.Should().BeTrue();

        var orgSummary = await harness.FlagStore.GetSummaryAsync("so-delete-mal");
        orgSummary.IsSuccess.Should().BeTrue();
        orgSummary.Value.Should().NotBeNull();
        orgSummary.Value!.TotalIncidents.Should().Be(1);
        orgSummary.Value.RecentMalwareNames.Should().Contain("EICAR-Test-File");
    }

    [Fact]
    public async Task PromoteToProcessed_And_PostFinalisation_Audit_Writes_Should_Mirror_Into_Processed_Bundle_Audit_Folder()
    {
        await using var harness = await CreateHarnessAsync();
        var now = DateTimeOffset.UtcNow;

        var session = SubmissionSession.Create("edc_edge", 1);
        (await harness.SubInfra.CreateSessionAsync(session)).IsSuccess.Should().BeTrue();
        (await harness.SubInfra.SaveDraftPayloadAsync(session.SubmissionId, """{"urn":204999}""")).IsSuccess.Should().BeTrue();

        // 1. Pre-finalisation audit entry (stored in payloads/{submissionId}/audit/)
        var preAudit = new SubmissionAuditEntry
        {
            EventId = Guid.CreateVersion7(),
            TimestampUtc = now.AddSeconds(-10),
            SubmissionId = session.SubmissionId,
            Action = "InitFileUpload",
            SchemaName = "edc_edge",
            SchemaVersion = 1,
            Outcome = new SubmissionAuditOutcome
            {
                Status = SubmissionAuditOutcomeStatus.AwaitingExternal,
                HttpStatus = 202,
                Message = "Upload initiated."
            }
        };
        (await harness.AuditStore.AppendAsync(preAudit)).IsSuccess.Should().BeTrue();

        // 2. Promote submission to processed bundle (copies pre-finalisation audit entries)
        var promote = await harness.SubInfra.PromoteToProcessedAsync(
            session.SubmissionId, "URN", "204999", "edc_edge", 1);
        promote.IsSuccess.Should().BeTrue();

        var finalisedSession = (await harness.SubInfra.GetSessionAsync(session.SubmissionId)).Value;
        finalisedSession.IsFinalised.Should().BeTrue();
        var bundlePrefix = finalisedSession.ProcessedBundlePrefix!;
        bundlePrefix.Should().NotBeNullOrWhiteSpace();

        // 3. Post-finalisation audit entries (FinaliseSubmission Succeeded + post-finalisation audited read)
        var finaliseAudit = new SubmissionAuditEntry
        {
            EventId = Guid.CreateVersion7(),
            TimestampUtc = now,
            SubmissionId = session.SubmissionId,
            Action = "FinaliseSubmission",
            SchemaName = "edc_edge",
            SchemaVersion = 1,
            Outcome = new SubmissionAuditOutcome
            {
                Status = SubmissionAuditOutcomeStatus.Succeeded,
                HttpStatus = 200,
                Message = "Submission finalised."
            }
        };
        var postReadAudit = new SubmissionAuditEntry
        {
            EventId = Guid.CreateVersion7(),
            TimestampUtc = now.AddSeconds(5),
            SubmissionId = session.SubmissionId,
            Action = "GetSubmissionFileDetail",
            SchemaName = "edc_edge",
            SchemaVersion = 1,
            Outcome = new SubmissionAuditOutcome
            {
                Status = SubmissionAuditOutcomeStatus.Succeeded,
                HttpStatus = 200,
                Message = "Post-finalisation read audited."
            }
        };

        (await harness.AuditStore.AppendAsync(finaliseAudit)).IsSuccess.Should().BeTrue();
        (await harness.AuditStore.AppendAsync(postReadAudit)).IsSuccess.Should().BeTrue();

        // 4. Verify all 3 entries exist in payloads/.../audit/ AND were copied/mirrored into processed/{bundlePrefix}audit/
        var payloadAudits = (await harness.AuditStore.ListAsync(session.SubmissionId)).Value;
        payloadAudits.Select(a => a.EventId).Should().ContainInOrder(preAudit.EventId, finaliseAudit.EventId, postReadAudit.EventId);

        var processedContainer = harness.BlobServiceClient.GetBlobContainerClient(harness.ProcessedContainerName);
        var mirroredEntries = new List<SubmissionAuditEntry>();
        await foreach (var blob in processedContainer.GetBlobsAsync(
            traits: BlobTraits.None,
            states: BlobStates.None,
            prefix: $"{bundlePrefix}audit/",
            cancellationToken: CancellationToken.None))
        {
            var download = await processedContainer.GetBlobClient(blob.Name).DownloadContentAsync();
            var deserialised = JsonSerializer.Deserialize<SubmissionAuditEntry>(download.Value.Content.ToString(), AuditJsonOptions);
            deserialised.Should().NotBeNull();
            mirroredEntries.Add(deserialised!);
        }

        mirroredEntries.Select(a => a.EventId).Should().BeEquivalentTo(
        [
            preAudit.EventId,
            finaliseAudit.EventId,
            postReadAudit.EventId
        ]);
        mirroredEntries.Select(a => a.Action).Should().BeEquivalentTo(
        [
            "InitFileUpload",
            "FinaliseSubmission",
            "GetSubmissionFileDetail"
        ]);
    }
}
