using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Azure.Messaging.EventGrid;
using EstateDataCollection.Admin.UI.Models;
using EstateDataCollection.Admin.UI.Models.ViewModels;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.UseCases.Files.HandleFileScanVerdict;
using EstateDataCollection.Application.UseCases.Files.MarkFileScanning;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissionDetail;
using EstateDataCollection.Application.Validation.Consistency;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Workflow.Bookmarks;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Resolvers;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Providers;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.AzureFunctions.Public.Events;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Infrastructure.Files;
using EstateDataCollection.Infrastructure.Files.Inspectors;
using EstateDataCollection.Infrastructure.Files.Validators;
using EstateDataCollection.Infrastructure.Workflow.Pipelines;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Json.Schema;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Files;

public sealed class FileTriagePipelinesAndAmbientEnrichmentTests
{
    private static readonly ProcessExecutionInstrumentation ProcessInstrumentation =
        new(NullLogger<ProcessExecutionInstrumentation>.Instance);

    private static PipelineDispatcher BuildTriageDispatcher(
        ILandingBlobStore landingBlobStore,
        IOrganisationSecurityFlagStore securityFlagStore,
        IWorkflowBookmarkStore? bookmarkStore = null)
    {
        var validatorCoord = new FileValidatorCoordinator([
            new MagicByteFileValidator(),
            new OoxmlMacroFileValidator(),
            new PdfHeaderFileValidator(),
            new CsvEncodingFileValidator(),
            new CadGisHeaderFileValidator()
        ]);
        var inspectorCoord = new FileInspectorCoordinator([
            new ImageFileInspector(),
            new PdfFileInspector()
        ]);

        var steps = new IWorkflowStep[]
        {
            new FileStreamIntegrityWorkflowStep(landingBlobStore),
            new FileContentValidationWorkflowStep(validatorCoord),
            new FileMetadataInspectionWorkflowStep(inspectorCoord),
            new FileMaliciousQuarantineWorkflowStep(landingBlobStore),
            new FileLandingCleanupWorkflowStep(landingBlobStore),
            new OrgSecurityFlagRecordingWorkflowStep(securityFlagStore)
        };

        var builtIns = new Application.Workflow.Pipelines.Interfaces.IBuiltInPipeline[]
        {
            new FileCleanTriagePipeline(),
            new FileMaliciousTriagePipeline(),
            new FileScanFailedTriagePipeline()
        };

        var provider = new BuiltInWorkflowDefinitionProvider(builtIns);
        var registry = new PipelineRegistry([provider]);
        var runner = new WorkflowRunner(steps, registry, ProcessInstrumentation);
        return new PipelineDispatcher(
            registry,
            runner,
            NullPipelineQueue.Instance,
            Options.Create(new ContractGroupOptions()),
            ProcessInstrumentation,
            bookmarkStore: bookmarkStore ?? NullWorkflowBookmarkStore.Instance);
    }

    private static ResolvedSchema CreateSchema(SchemaFilePolicy filePolicy, SchemaValidationPolicy? valPolicy = null)
    {
        var raw = """{"type":"object","properties":{"urn":{"type":"integer"}}}""";
        var meta = SchemaMetadata.CreateDraft("survey", 1, raw, validationPolicy: valPolicy, filePolicy: filePolicy);
        return new ResolvedSchema(meta, JsonSchema.FromText(raw));
    }

    [Fact]
    public async Task CleanVerdict_Should_Stream_Validate_Commit_Core_Delete_Landing_And_Resume_Bookmark()
    {
        var session = SubmissionSession.Create("survey", 1);
        var now = DateTimeOffset.UtcNow;
        var pdfBytes = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n%%EOF\n");
        var envelope = SubmissionFileEnvelope.Create(
            session.SubmissionId, "so-acme", "report.pdf", "report.pdf", ".pdf",
            "application/pdf", pdfBytes.Length, now, now.AddMinutes(15), $"{session.SubmissionId}/file");
        envelope.MarkScanning(now);

        var savedEnvelopes = new List<SubmissionFileEnvelope>();
        string? storedContentBlob = null;
        string? storedSha256 = null;
        var landingDeleted = false;

        var landingStore = Substitute.For<ILandingBlobStore>();
        landingStore.OpenReadWithETagAsync(envelope.LandingBlobName!, "\"etag-1\"", Arg.Any<CancellationToken>())
            .Returns(Result<LandingBlobOpenReadResult>.Success(
                new LandingBlobOpenReadResult(new MemoryStream(pdfBytes), pdfBytes.Length, "\"etag-1\"")));
        landingStore.DeleteLandingBlobAsync(envelope.LandingBlobName!, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                landingDeleted = true;
                return Result<bool>.Success(true);
            });

        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.GetEnvelopeAsync(session.SubmissionId, envelope.FileId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionFileRecord?>.Success(new SubmissionFileRecord(envelope, "\"env-1\"")));
        fileStore.ListEnvelopesAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SubmissionFileRecord>>.Success([new SubmissionFileRecord(envelope, "\"env-1\"")]));
        fileStore.SaveEnvelopeAsync(Arg.Any<SubmissionFileEnvelope>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var env = call.ArgAt<SubmissionFileEnvelope>(0);
                savedEnvelopes.Add(env);
                return Result<SubmissionFileRecord>.Success(new SubmissionFileRecord(env, $"\"env-{savedEnvelopes.Count + 1}\""));
            });
        fileStore.SaveContentAsync(session.SubmissionId, envelope.FileId, Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                storedSha256 = call.ArgAt<string>(4);
                storedContentBlob = $"{session.SubmissionId}/files/content/{envelope.FileId}";
                return Result<string>.Success(storedContentBlob);
            });

        var bookmark = new WorkflowSuspensionBookmark
        {
            OriginExecutionId = Guid.CreateVersion7(),
            PipelineName = PipelineNames.FileUploadPreflight,
            SuspendedAtStepId = WorkflowStepIds.FileAwaitExternalScan,
            WaitingForEvent = FileAwaitExternalScanWorkflowStep.WaitingEventName,
            CorrelationKey = envelope.FileId.ToString(),
            EntityType = "SubmissionFile",
            SuspendedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(30),
            UpdatedAtUtc = now
        };
        WorkflowSuspensionBookmark? savedBookmark = null;
        var bookmarkStore = Substitute.For<IWorkflowBookmarkStore>();
        bookmarkStore.GetAsync(PipelineNames.FileUploadPreflight, envelope.FileId.ToString(), Arg.Any<CancellationToken>())
            .Returns(Result<WorkflowBookmarkRecord?>.Success(new WorkflowBookmarkRecord(bookmark, "\"bm-1\"")));
        bookmarkStore.SaveAsync(Arg.Any<WorkflowSuspensionBookmark>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                savedBookmark = call.ArgAt<WorkflowSuspensionBookmark>(0);
                return Result<WorkflowBookmarkRecord>.Success(new WorkflowBookmarkRecord(savedBookmark, "\"bm-2\""));
            });

        var subInfra = Substitute.For<ISubmissionInfrastructure>();
        subInfra.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var evalService = Substitute.For<ISubmissionEvaluationService>();
        evalService.ResolveSchemaForSessionAsync(session, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(CreateSchema(new SchemaFilePolicy { Enabled = true })));

        var dispatcher = BuildTriageDispatcher(landingStore, NullOrganisationSecurityFlagStore.Instance, bookmarkStore);

        var useCase = new HandleFileScanVerdictUseCase(
            subInfra, evalService, fileStore, landingStore, dispatcher, bookmarkStore,
            Options.Create(new ValidationOptions()),
            Options.Create(new FileManagementOptions()),
            new HandleFileScanVerdictUseCaseInstrumentation(NullLogger<HandleFileScanVerdictUseCase>.Instance));

        var result = await useCase.ExecuteAsync(new HandleFileScanVerdictRequest(
            session.SubmissionId, envelope.FileId, envelope.LandingBlobName!,
            FileScanVerdict.Clean, ScannedETag: "\"etag-1\"", DefenderCorrelationId: "def-123"));

        result.IsSuccess.Should().BeTrue();
        result.Value.FinalStatus.Should().Be(SubmissionFileStatus.Ready);
        storedContentBlob.Should().NotBeNullOrWhiteSpace();
        storedSha256.Should().NotBeNullOrWhiteSpace();
        landingDeleted.Should().BeTrue();
        envelope.Status.Should().Be(SubmissionFileStatus.Ready);
        envelope.OriginalSha256.Should().Be(storedSha256);
        savedBookmark.Should().NotBeNull();
        savedBookmark!.Status.Should().Be(WorkflowBookmarkStatus.Resumed);
    }

    [Fact]
    public async Task CleanVerdict_On_ETag_Mismatch_TOCTOU_Should_Mark_Invalid_Delete_Landing_And_Never_Write_Core()
    {
        var session = SubmissionSession.Create("survey", 1);
        var now = DateTimeOffset.UtcNow;
        var envelope = SubmissionFileEnvelope.Create(
            session.SubmissionId, "so-acme", "photo.jpg", "photo.jpg", ".jpg",
            "image/jpeg", 1024, now, now.AddMinutes(15), $"{session.SubmissionId}/file");
        envelope.MarkScanning(now);

        var landingStore = Substitute.For<ILandingBlobStore>();
        landingStore.OpenReadWithETagAsync(envelope.LandingBlobName!, "\"scanned-etag\"", Arg.Any<CancellationToken>())
            .Returns(Result<LandingBlobOpenReadResult>.Success(
                new LandingBlobOpenReadResult(null, 0, null, IsETagMismatch: true)));
        landingStore.DeleteLandingBlobAsync(envelope.LandingBlobName!, Arg.Any<CancellationToken>())
            .Returns(Result<bool>.Success(true));

        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.GetEnvelopeAsync(session.SubmissionId, envelope.FileId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionFileRecord?>.Success(new SubmissionFileRecord(envelope, "\"e1\"")));
        fileStore.ListEnvelopesAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SubmissionFileRecord>>.Success([new SubmissionFileRecord(envelope, "\"e1\"")]));
        fileStore.SaveEnvelopeAsync(Arg.Any<SubmissionFileEnvelope>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => Result<SubmissionFileRecord>.Success(new SubmissionFileRecord(call.ArgAt<SubmissionFileEnvelope>(0), "\"e2\"")));

        var subInfra = Substitute.For<ISubmissionInfrastructure>();
        subInfra.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var evalService = Substitute.For<ISubmissionEvaluationService>();
        evalService.ResolveSchemaForSessionAsync(session, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(CreateSchema(new SchemaFilePolicy { Enabled = true })));

        var dispatcher = BuildTriageDispatcher(landingStore, NullOrganisationSecurityFlagStore.Instance);
        var useCase = new HandleFileScanVerdictUseCase(
            subInfra, evalService, fileStore, landingStore, dispatcher, NullWorkflowBookmarkStore.Instance,
            Options.Create(new ValidationOptions()),
            Options.Create(new FileManagementOptions()),
            new HandleFileScanVerdictUseCaseInstrumentation(NullLogger<HandleFileScanVerdictUseCase>.Instance));

        var result = await useCase.ExecuteAsync(new HandleFileScanVerdictRequest(
            session.SubmissionId, envelope.FileId, envelope.LandingBlobName!,
            FileScanVerdict.Clean, ScannedETag: "\"scanned-etag\""));

        // Returns Success to Event Grid (permanent rejection, never retried for 24h)
        result.IsSuccess.Should().BeTrue();
        result.Value.FinalStatus.Should().Be(SubmissionFileStatus.Invalid);
        envelope.Status.Should().Be(SubmissionFileStatus.Invalid);
        await fileStore.DidNotReceiveWithAnyArgs().SaveContentAsync(default, default, default!, default!, default!, default);
        await landingStore.Received(1).DeleteLandingBlobAsync(envelope.LandingBlobName!, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MaliciousVerdict_Should_Skip_Or_Run_Quarantine_Per_Option_Delete_Landing_And_Record_SecurityFlag(
        bool quarantineConfigured)
    {
        var session = SubmissionSession.Create("survey", 1);
        var now = DateTimeOffset.UtcNow;
        var envelope = SubmissionFileEnvelope.Create(
            session.SubmissionId, "so-acme", "eicar.pdf", "eicar.pdf", ".pdf",
            "application/pdf", 68, now, now.AddMinutes(15), $"{session.SubmissionId}/file");
        envelope.MarkScanning(now);

        var landingStore = Substitute.For<ILandingBlobStore>();
        landingStore.IsQuarantineConfigured.Returns(quarantineConfigured);
        landingStore.CopyToQuarantineAsync(envelope.LandingBlobName!, "so-acme", session.SubmissionId, envelope.FileId, Arg.Any<CancellationToken>())
            .Returns(Result<string?>.Success(quarantineConfigured ? $"so-acme/{session.SubmissionId}/{envelope.FileId}" : null));
        landingStore.DeleteLandingBlobAsync(envelope.LandingBlobName!, Arg.Any<CancellationToken>())
            .Returns(Result<bool>.Success(true));

        OrganisationSecurityFlag? recordedFlag = null;
        var flagStore = Substitute.For<IOrganisationSecurityFlagStore>();
        flagStore.AppendFlagAsync(Arg.Any<OrganisationSecurityFlag>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                recordedFlag = call.ArgAt<OrganisationSecurityFlag>(0);
                return Result<string>.Success("security-flags/so-acme/flag.json");
            });

        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.GetEnvelopeAsync(session.SubmissionId, envelope.FileId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionFileRecord?>.Success(new SubmissionFileRecord(envelope, "\"e1\"")));
        fileStore.SaveEnvelopeAsync(Arg.Any<SubmissionFileEnvelope>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => Result<SubmissionFileRecord>.Success(new SubmissionFileRecord(call.ArgAt<SubmissionFileEnvelope>(0), "\"e2\"")));

        var subInfra = Substitute.For<ISubmissionInfrastructure>();
        subInfra.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var dispatcher = BuildTriageDispatcher(landingStore, flagStore);
        var useCase = new HandleFileScanVerdictUseCase(
            subInfra, Substitute.For<ISubmissionEvaluationService>(), fileStore, landingStore, dispatcher,
            NullWorkflowBookmarkStore.Instance, Options.Create(new ValidationOptions()),
            Options.Create(new FileManagementOptions()),
            new HandleFileScanVerdictUseCaseInstrumentation(NullLogger<HandleFileScanVerdictUseCase>.Instance));

        var result = await useCase.ExecuteAsync(new HandleFileScanVerdictRequest(
            session.SubmissionId, envelope.FileId, envelope.LandingBlobName!,
            FileScanVerdict.Malicious, DefenderCorrelationId: "def-mal-1", MalwareNames: ["EICAR-Test-File"]));

        result.IsSuccess.Should().BeTrue();
        result.Value.FinalStatus.Should().Be(SubmissionFileStatus.Unsafe);
        envelope.Status.Should().Be(SubmissionFileStatus.Unsafe);
        recordedFlag.Should().NotBeNull();
        recordedFlag!.OrgKey.Should().Be("so-acme");
        recordedFlag.MalwareNamesFound.Should().Contain("EICAR-Test-File");

        await landingStore.Received(1).DeleteLandingBlobAsync(envelope.LandingBlobName!, Arg.Any<CancellationToken>());
        if (quarantineConfigured)
        {
            await landingStore.Received(1).CopyToQuarantineAsync(envelope.LandingBlobName!, "so-acme", session.SubmissionId, envelope.FileId, Arg.Any<CancellationToken>());
            envelope.BinaryState.Should().Be(FileBinaryState.QuarantinedAndDeletedFromLanding);
            envelope.QuarantineBlobName.Should().NotBeNullOrWhiteSpace();
        }
        else
        {
            await landingStore.DidNotReceiveWithAnyArgs().CopyToQuarantineAsync(default!, default!, default, default, default);
            envelope.BinaryState.Should().Be(FileBinaryState.Deleted);
            envelope.QuarantineBlobName.Should().BeNull();
        }
    }

    [Fact]
    public async Task MarkFileScanningUseCase_Should_Delete_Rogue_Landing_Blob_For_Terminal_Envelope()
    {
        var session = SubmissionSession.Create("survey", 1);
        var now = DateTimeOffset.UtcNow;
        var deletedEnv = SubmissionFileEnvelope.Create(
            session.SubmissionId, "so-acme", "doc.pdf", "doc.pdf", ".pdf",
            "application/pdf", 100, now, now.AddMinutes(10), $"{session.SubmissionId}/file");
        deletedEnv.MarkDeleted(now, binaryDeleted: true);

        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.GetEnvelopeAsync(session.SubmissionId, deletedEnv.FileId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionFileRecord?>.Success(new SubmissionFileRecord(deletedEnv, "\"e1\"")));

        var landingStore = Substitute.For<ILandingBlobStore>();
        landingStore.DeleteLandingBlobAsync(deletedEnv.LandingBlobName!, Arg.Any<CancellationToken>())
            .Returns(Result<bool>.Success(true));

        var subInfra = Substitute.For<ISubmissionInfrastructure>();
        subInfra.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var useCase = new MarkFileScanningUseCase(
            subInfra, fileStore, landingStore,
            new MarkFileScanningUseCaseInstrumentation(NullLogger<MarkFileScanningUseCase>.Instance));

        var result = await useCase.ExecuteAsync(new MarkFileScanningRequest(
            session.SubmissionId, deletedEnv.FileId, deletedEnv.LandingBlobName!));

        result.IsSuccess.Should().BeTrue();
        result.Value.RogueBlobDeleted.Should().BeTrue();
        result.Value.TransitionedToScanning.Should().BeFalse();
        await landingStore.Received(1).DeleteLandingBlobAsync(deletedEnv.LandingBlobName!, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void LandingEventGridParser_Should_Parse_Defender_And_Map_Verdicts_FailClosed()
    {
        var subId = Guid.CreateVersion7();
        var fileId = Guid.CreateVersion7();
        var data = new
        {
            blobUri = $"https://stlanding.blob.core.windows.net/landing/{subId}/{fileId}",
            eTag = "\"0x8DD1234\"",
            correlationId = "corr-42",
            scanResultType = "No threats found",
            scanResultDetails = new { malwareNamesFound = Array.Empty<string>() }
        };

        var gridEvent = new EventGridEvent(
            subject: $"/blobServices/default/containers/landing/blobs/{subId}/{fileId}",
            eventType: "Microsoft.Security.MalwareScanningResult",
            dataVersion: "1.0",
            data: BinaryData.FromObjectAsJson(data));

        LandingEventGridParser.TryParseDefenderVerdict(gridEvent, "landing", out var parsed).Should().BeTrue();
        parsed!.SubmissionId.Should().Be(subId);
        parsed.FileId.Should().Be(fileId);
        parsed.Verdict.Should().Be(FileScanVerdict.Clean);
        parsed.ScannedETag.Should().Be("\"0x8DD1234\"");

        LandingEventGridParser.MapDefenderVerdict("Malicious").Should().Be(FileScanVerdict.Malicious);
        LandingEventGridParser.MapDefenderVerdict("Not scanned").Should().Be(FileScanVerdict.NotScanned);
        LandingEventGridParser.MapDefenderVerdict("SomethingUnexpected").Should().Be(FileScanVerdict.Unknown);
    }

    [Fact]
    public async Task SubmissionFilesEnrichmentStep_Should_AutoEnable_With_FilePolicy_And_Project_AmbientFiles()
    {
        // Auto-enable check in WorkflowStepActivationResolver
        WorkflowStepActivationResolver.IsStepEnabled(
            WorkflowStepIds.SubmissionFilesEnrichment,
            defaultEnabled: false,
            policy: null,
            options: new ValidationOptions(),
            filePolicy: new SchemaFilePolicy { Enabled = false }).Should().BeFalse();

        WorkflowStepActivationResolver.IsStepEnabled(
            WorkflowStepIds.SubmissionFilesEnrichment,
            defaultEnabled: false,
            policy: null,
            options: new ValidationOptions(),
            filePolicy: new SchemaFilePolicy { Enabled = true }).Should().BeTrue();

        // Explicit schema override can still turn it off
        var optOutPolicy = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>
            {
                [WorkflowStepIds.SubmissionFilesEnrichment] = new(enabled: false)
            }
        };
        WorkflowStepActivationResolver.IsStepEnabled(
            WorkflowStepIds.SubmissionFilesEnrichment,
            defaultEnabled: false,
            policy: optOutPolicy,
            options: new ValidationOptions(),
            filePolicy: new SchemaFilePolicy { Enabled = true }).Should().BeFalse();

        // Runtime ambient.files projection
        var subId = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        var env = SubmissionFileEnvelope.Create(
            subId, "so-acme", "site.png", "site.png", ".png", "image/png", 2048,
            now, now.AddMinutes(15), $"{subId}/f1", category: "site-photo");
        env.MarkReady(now, 2048, "image/png", "abc123", $"{subId}/files/content/{env.FileId}",
            new FileExtractedMetadata { Width = 800, Height = 600 });

        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.ListEnvelopesAsync(subId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SubmissionFileRecord>>.Success([new SubmissionFileRecord(env, "\"e1\"")]));

        var fileOpts = Options.Create(new FileManagementOptions());
        var step = new SubmissionFilesEnrichmentWorkflowStep(
            fileStore,
            new SubmissionFileReadinessEvaluator(fileStore, fileOpts),
            fileOpts);

        var schema = CreateSchema(new SchemaFilePolicy { Enabled = true });
        var ctx = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":100001}""",
            new ValidationOptions(),
            submissionId: subId);

        var stepCtx = new WorkflowStepExecutionContext(
            new WorkflowStepAddress(PipelineNames.SubmissionFinalise, step.StepId),
            new WorkflowStepBinding(step.StepId, Required: false),
            SchemaStepPolicy: null,
            EffectiveEnabled: true,
            PreviousStepSucceeded: true);

        var outcome = await step.ExecuteAsync(ctx, stepCtx);
        outcome.IsSuccess.Should().BeTrue();

        ctx.AmbientContext.Should().ContainKey("files");
        ctx.AmbientContext.Should().ContainKey("ambient");
        var filesObj = ctx.AmbientContext["files"]!.AsObject();
        filesObj["summary"]!["readyCount"]!.GetValue<int>().Should().Be(1);
        filesObj["items"]!.AsArray()[0]!["status"]!.GetValue<string>().Should().Be("Ready");
        filesObj["byCategory"]!["site-photo"]!.AsArray().Should().HaveCount(1);
        filesObj["byId"]![env.FileId.ToString()]!["extractedMetadata"]!["width"]!.GetValue<int>().Should().Be(800);
    }

    [Fact]
    public void ContractConsistencyAnalyser_Should_Flag_ExtractedMetadata_When_MetadataInspection_Is_Disabled()
    {
        var analyser = TestValidationFactory.CreateContractConsistencyAnalyser();
        var rules = new List<BusinessRule>
        {
            new()
            {
                Id = "R-IMG-WIDTH",
                Engine = "cel",
                Path = "/",
                Implementation = JsonValue.Create("ambient.files.items.all(f, f.extractedMetadata.width >= 640)")
            }
        };

        var disabledReport = analyser.Analyse(new ContractConsistencyAnalysisRequest(
            RawSchemaJson: """{"type":"object","properties":{"urn":{"type":"integer"}}}""",
            Rules: rules,
            FilePolicy: new SchemaFilePolicy { Enabled = true },
            ValidationOptions: new ValidationOptions()));

        disabledReport.Warnings.Should().Contain(w => w.Message.Contains(WorkflowStepIds.FileMetadataInspection));

        var enabledReport = analyser.Analyse(new ContractConsistencyAnalysisRequest(
            RawSchemaJson: """{"type":"object","properties":{"urn":{"type":"integer"}}}""",
            Rules: rules,
            FilePolicy: new SchemaFilePolicy { Enabled = true },
            ValidationPolicy: new SchemaValidationPolicy
            {
                Steps = new Dictionary<string, WorkflowStepPolicy>
                {
                    [WorkflowStepIds.FileMetadataInspection] = new(enabled: true)
                }
            },
            ValidationOptions: new ValidationOptions()));

        enabledReport.Warnings.Should().NotContain(w => w.Message.Contains(WorkflowStepIds.FileMetadataInspection));
    }

    [Fact]
    public void SubmissionDetailViewModel_Should_FormatBytes_Up_To_GB_And_Expose_Files_Tab()
    {
        SubmissionDetailViewModel.FormatBytes(512).Should().Be("512 B");
        SubmissionDetailViewModel.FormatBytes(2048).Should().Be("2.0 KB");
        SubmissionDetailViewModel.FormatBytes(5L * 1024 * 1024).Should().Be("5.00 MB");
        SubmissionDetailViewModel.FormatBytes(2L * 1024 * 1024 * 1024).Should().Be("2.00 GB");

        var session = SubmissionSession.Create("survey", 1);
        var env = SubmissionFileEnvelope.Create(
            session.SubmissionId, "so-acme", "photo.png", "photo.png", ".png",
            "image/png", 4096, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(15), "landing/blob");

        var detail = new GetSubmissionDetailResult(
            Session: session,
            RawSessionJson: "{}",
            DraftItems: [],
            MergedDraftPayloadJson: null,
            ProcessedArtifact: null,
            IsReadyToFinalise: false,
            PendingErrors: [],
            NextSteps: [],
            NextStepsSummary: null,
            ResolvedIdentifierType: null,
            ResolvedIdentifierValue: null,
            AuditEntries: [],
            FileEnvelopes: [env]);

        var vm = new SubmissionDetailViewModel(new AdminPageMeta("Detail", "submissions"), detail);
        vm.FileCount.Should().Be(1);
        vm.FilesTab.Should().NotBeNull();
        vm.FileItems.Should().ContainSingle(f => f.FileName == "photo.png" && f.Status.Key == SubmissionFileStatus.AwaitingUpload);
    }
}
