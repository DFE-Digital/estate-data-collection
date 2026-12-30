using System.Text;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Application.UseCases.Files.DeleteSubmissionFile;
using EstateDataCollection.Application.UseCases.Files.DownloadSubmissionFileContent;
using EstateDataCollection.Application.UseCases.Files.GetSubmissionFile;
using EstateDataCollection.Application.UseCases.Files.InitFileUpload;
using EstateDataCollection.Application.UseCases.Files.ListSubmissionFiles;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Application.UseCases.Submissions.GetSubmissionStatus;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Providers;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using Json.Schema;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Files;

public class FileUploadPreflightAndUseCasesTests
{
    private static readonly ProcessExecutionInstrumentation ProcessInstrumentation =
        new(NullLogger<ProcessExecutionInstrumentation>.Instance);

    private static (PipelineDispatcher Dispatcher, IWorkflowBookmarkStore BookmarkStore) BuildPreflightDispatcher(
        FileManagementOptions fileOptions,
        IWorkflowBookmarkStore? bookmarkStore = null)
    {
        var opts = Options.Create(fileOptions);
        var validator = new FileTypePolicyValidator(opts);
        IWorkflowStep[] steps =
        [
            new FilePolicyValidationWorkflowStep(validator),
            new FileQuotaCheckWorkflowStep(),
            new FileAwaitExternalScanWorkflowStep(opts)
        ];

        var provider = new BuiltInWorkflowDefinitionProvider([new FileUploadPreflightPipeline()]);
        var registry = new PipelineRegistry([provider]);
        var runner = new WorkflowRunner(steps, registry, ProcessInstrumentation);

        var store = bookmarkStore ?? Substitute.For<IWorkflowBookmarkStore>();
        if (bookmarkStore is null)
        {
            store.SaveAsync(Arg.Any<WorkflowSuspensionBookmark>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns(call => Result<WorkflowBookmarkRecord>.Success(
                    new WorkflowBookmarkRecord(call.ArgAt<WorkflowSuspensionBookmark>(0), "\"bm-etag-1\"")));
        }

        var dispatcher = new PipelineDispatcher(
            registry,
            runner,
            Substitute.For<Application.Workflow.Dispatch.Interfaces.IPipelineQueue>(),
            Options.Create(new ContractGroupOptions()),
            ProcessInstrumentation,
            bookmarkStore: store);

        return (dispatcher, store);
    }

    private static ResolvedSchema CreateSchemaWithFilePolicy(SchemaFilePolicy? filePolicy, bool retired = false)
    {
        var metadata = SchemaMetadata.CreateDraft(
            "survey",
            1,
            "{\"type\":\"object\"}",
            filePolicy: filePolicy);

        if (retired)
        {
            metadata.Retire();
        }

        return new ResolvedSchema(metadata, JsonSchema.FromText(metadata.RawJsonSchema));
    }

    [Fact]
    public async Task InitFileUploadUseCase_Should_Run_Preflight_Suspend_Bookmark_Mint_Sas_Save_Envelope_And_Audit_AwaitingExternal()
    {
        var fileOptions = new FileManagementOptions
        {
            Provider = FileStorageProviderKind.AzureBlob,
            SasExpiryMinutes = 15,
            ScanTimeoutMinutes = 30
        };

        WorkflowSuspensionBookmark? savedBookmark = null;
        var bookmarkStore = Substitute.For<IWorkflowBookmarkStore>();
        bookmarkStore.SaveAsync(Arg.Any<WorkflowSuspensionBookmark>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                savedBookmark = call.ArgAt<WorkflowSuspensionBookmark>(0);
                return Result<WorkflowBookmarkRecord>.Success(new WorkflowBookmarkRecord(savedBookmark, "\"bm-1\""));
            });

        var (dispatcher, _) = BuildPreflightDispatcher(fileOptions, bookmarkStore);

        var session = SubmissionSession.Create("survey", 1);
        var resolvedSchema = CreateSchemaWithFilePolicy(new SchemaFilePolicy { Enabled = true, AllowedExtensions = [".pdf"] });

        var subInfra = Substitute.For<ISubmissionInfrastructure>();
        subInfra.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var evalService = Substitute.For<ISubmissionEvaluationService>();
        evalService.ResolveSchemaForSessionAsync(session, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolvedSchema));

        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.ListEnvelopesAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SubmissionFileRecord>>.Success([]));
        SubmissionFileEnvelope? savedEnvelope = null;
        fileStore.SaveEnvelopeAsync(Arg.Any<SubmissionFileEnvelope>(), null, Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                savedEnvelope = call.ArgAt<SubmissionFileEnvelope>(0);
                return Result<SubmissionFileRecord>.Success(new SubmissionFileRecord(savedEnvelope, "\"env-etag-1\""));
            });

        var landingStore = Substitute.For<ILandingBlobStore>();
        landingStore.BuildLandingBlobName(session.SubmissionId, Arg.Any<Guid>())
            .Returns(call => $"{call.ArgAt<Guid>(0)}/{call.ArgAt<Guid>(1)}");

        var sasGenerator = Substitute.For<ISasTokenGenerator>();
        sasGenerator.GenerateUploadSasAsync(session.SubmissionId, Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Result<SasUploadToken>.Success(new SasUploadToken(
                UploadUrl: new Uri($"https://landing.blob.core.windows.net/landing/{call.ArgAt<string>(2)}?sp=cw"),
                ExpiresAtUtc: DateTimeOffset.UtcNow.AddMinutes(15),
                HttpMethod: "PUT",
                RequiredHeaders: new Dictionary<string, string> { ["x-ms-blob-type"] = "BlockBlob" })));

        var auditStore = Substitute.For<ISubmissionAuditStore>();
        SubmissionAuditEntry? auditEntry = null;
        auditStore.AppendAsync(Arg.Any<SubmissionAuditEntry>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                auditEntry = call.ArgAt<SubmissionAuditEntry>(0);
                return Task.FromResult(Result<string>.Success("audit/entry.json"));
            });

        var actorContext = new ActorContext();
        actorContext.SetActor("so-acme-01", "FaUApiSubscriptionKey", actorName: "Acme Surveyors", subscriptionId: "so-acme-01");

        var useCase = new InitFileUploadUseCase(
            subInfra,
            evalService,
            fileStore,
            landingStore,
            sasGenerator,
            dispatcher,
            bookmarkStore,
            Options.Create(new ValidationOptions()),
            Options.Create(fileOptions),
            new InitFileUploadUseCaseInstrumentation(NullLogger<InitFileUploadUseCase>.Instance),
            actorContext);

        var decorated = new ExecutionScopeDecorator<InitFileUploadResult, InitFileUploadRequest>(
            useCase,
            [new SubmissionExecutionAuditSink(auditStore)],
            auditStore,
            ProcessInstrumentation);

        var result = await decorated.ExecuteAsync(new InitFileUploadRequest(
            SubmissionId: session.SubmissionId,
            FileName: "site report.pdf",
            ContentType: "application/pdf",
            SizeBytes: 2048));

        result.IsSuccess.Should().BeTrue();
        result.Value.File.FileName.Should().Be("site_report.pdf");
        result.Value.File.Status.Key.Should().Be(SubmissionFileStatus.AwaitingUpload);
        result.Value.UploadHttpMethod.Should().Be("PUT");
        result.Value.RetryAfterSeconds.Should().Be(5);
        result.Value.StatusUrl.Should().Contain(result.Value.File.FileId.ToString());

        savedEnvelope.Should().NotBeNull();
        savedEnvelope!.FileId.Should().Be(result.Value.File.FileId);
        savedEnvelope.OwnerOrgKey.Should().Be("so-acme-01");
        savedEnvelope.UploadedByActorId.Should().Be("so-acme-01");
        savedEnvelope.Status.Should().Be(SubmissionFileStatus.AwaitingUpload);

        savedBookmark.Should().NotBeNull();
        savedBookmark!.PipelineName.Should().Be(PipelineNames.FileUploadPreflight);
        savedBookmark.WaitingForEvent.Should().Be(FileAwaitExternalScanWorkflowStep.WaitingEventName);
        savedBookmark.CorrelationKey.Should().Be(
            FileAwaitExternalScanWorkflowStep.BuildCorrelationKey(session.SubmissionId, result.Value.File.FileId));
        savedBookmark.Status.Should().Be(WorkflowBookmarkStatus.Suspended);

        auditEntry.Should().NotBeNull();
        auditEntry!.Action.Should().Be("InitFileUpload");
        auditEntry.Outcome.Status.Should().Be(SubmissionAuditOutcomeStatus.AwaitingExternal);
        auditEntry.Outcome.HttpStatus.Should().Be(202);
    }

    [Fact]
    public async Task InitFileUploadUseCase_Should_Enforce_Active_Quota_And_Total_Envelope_AntiFlooding_Cap()
    {
        var fileOptions = new FileManagementOptions
        {
            MaxFilesPerSubmission = 2,
            MaxTotalEnvelopesPerSubmission = 3
        };
        var (dispatcher, bookmarkStore) = BuildPreflightDispatcher(fileOptions);

        var session = SubmissionSession.Create("survey", 1);
        var resolvedSchema = CreateSchemaWithFilePolicy(new SchemaFilePolicy { Enabled = true });

        var now = DateTimeOffset.UtcNow;
        var deleted1 = SubmissionFileEnvelope.Create(session.SubmissionId, "org", "a.pdf", "a.pdf", ".pdf", "application/pdf", 100, now, now.AddMinutes(10), "sub/1");
        deleted1.MarkDeleted(now, false);
        var deleted2 = SubmissionFileEnvelope.Create(session.SubmissionId, "org", "b.pdf", "b.pdf", ".pdf", "application/pdf", 100, now, now.AddMinutes(10), "sub/2");
        deleted2.MarkDeleted(now, false);
        var deleted3 = SubmissionFileEnvelope.Create(session.SubmissionId, "org", "c.pdf", "c.pdf", ".pdf", "application/pdf", 100, now, now.AddMinutes(10), "sub/3");
        deleted3.MarkDeleted(now, false);

        var subInfra = Substitute.For<ISubmissionInfrastructure>();
        subInfra.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var evalService = Substitute.For<ISubmissionEvaluationService>();
        evalService.ResolveSchemaForSessionAsync(session, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolvedSchema));

        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.ListEnvelopesAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SubmissionFileRecord>>.Success([
                new SubmissionFileRecord(deleted1, "\"1\""),
                new SubmissionFileRecord(deleted2, "\"2\""),
                new SubmissionFileRecord(deleted3, "\"3\"")
            ]));

        var sasGenerator = Substitute.For<ISasTokenGenerator>();

        var useCase = new InitFileUploadUseCase(
            subInfra,
            evalService,
            fileStore,
            NullLandingBlobStore.Instance,
            sasGenerator,
            dispatcher,
            bookmarkStore,
            Options.Create(new ValidationOptions()),
            Options.Create(fileOptions),
            new InitFileUploadUseCaseInstrumentation(NullLogger<InitFileUploadUseCase>.Instance),
            new ActorContext());

        var result = await useCase.ExecuteAsync(new InitFileUploadRequest(
            session.SubmissionId, "d.pdf", "application/pdf", 100));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("File.QuotaExceeded");
        await sasGenerator.DidNotReceiveWithAnyArgs().GenerateUploadSasAsync(default, default, default!, default);
    }

    [Fact]
    public async Task InitFileUploadUseCase_Should_Cancel_Bookmark_When_Sas_Mint_Fails_With_503()
    {
        var fileOptions = new FileManagementOptions { Provider = FileStorageProviderKind.Null };
        WorkflowSuspensionBookmark? persistedBookmark = null;
        var savedBookmarks = new List<WorkflowSuspensionBookmark>();

        var bookmarkStore = Substitute.For<IWorkflowBookmarkStore>();
        bookmarkStore.SaveAsync(Arg.Any<WorkflowSuspensionBookmark>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                persistedBookmark = call.ArgAt<WorkflowSuspensionBookmark>(0);
                savedBookmarks.Add(persistedBookmark);
                return Result<WorkflowBookmarkRecord>.Success(new WorkflowBookmarkRecord(persistedBookmark, "\"bm-1\""));
            });
        bookmarkStore.GetAsync(PipelineNames.FileUploadPreflight, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Result<WorkflowBookmarkRecord?>.Success(
                persistedBookmark is not null ? new WorkflowBookmarkRecord(persistedBookmark, "\"bm-1\"") : null));

        var (dispatcher, _) = BuildPreflightDispatcher(fileOptions, bookmarkStore);

        var session = SubmissionSession.Create("survey", 1);
        var resolvedSchema = CreateSchemaWithFilePolicy(new SchemaFilePolicy { Enabled = true });

        var subInfra = Substitute.For<ISubmissionInfrastructure>();
        subInfra.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var evalService = Substitute.For<ISubmissionEvaluationService>();
        evalService.ResolveSchemaForSessionAsync(session, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(resolvedSchema));

        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.ListEnvelopesAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SubmissionFileRecord>>.Success([]));

        var useCase = new InitFileUploadUseCase(
            subInfra,
            evalService,
            fileStore,
            NullLandingBlobStore.Instance,
            NullSasTokenGenerator.Instance,
            dispatcher,
            bookmarkStore,
            Options.Create(new ValidationOptions()),
            Options.Create(fileOptions),
            new InitFileUploadUseCaseInstrumentation(NullLogger<InitFileUploadUseCase>.Instance),
            new ActorContext());

        var result = await useCase.ExecuteAsync(new InitFileUploadRequest(
            session.SubmissionId, "a.pdf", "application/pdf", 1024));

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.ServiceUnavailable);
        result.Error.Code.Should().Be("File.StorageNotConfigured");
        savedBookmarks.Should().HaveCount(2);
        savedBookmarks[^1].Status.Should().Be(WorkflowBookmarkStatus.Cancelled);
    }

    [Theory]
    [InlineData(FileReadAuditMode.None, false, 0)]
    [InlineData(FileReadAuditMode.None, true, 0)]
    [InlineData(FileReadAuditMode.ResponsesOnly, false, 1)]
    [InlineData(FileReadAuditMode.ResponsesOnly, true, 0)]
    [InlineData(FileReadAuditMode.All, false, 1)]
    [InlineData(FileReadAuditMode.All, true, 1)]
    public async Task GetSubmissionFileUseCase_Should_Honour_ReadAuditMode_And_Conditional_304(
        FileReadAuditMode auditMode,
        bool sendMatchingETag,
        int expectedAuditWrites)
    {
        var session = SubmissionSession.Create("survey", 1);
        var now = DateTimeOffset.UtcNow;
        var envelope = SubmissionFileEnvelope.Create(
            session.SubmissionId, "org-1", "report.pdf", "report.pdf", ".pdf", "application/pdf",
            1024, now, now.AddMinutes(15), $"{session.SubmissionId}/f1");

        var subInfra = Substitute.For<ISubmissionInfrastructure>();
        subInfra.GetSessionAsync(session.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(session));

        var evalService = Substitute.For<ISubmissionEvaluationService>();

        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.GetEnvelopeAsync(session.SubmissionId, envelope.FileId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionFileRecord?>.Success(new SubmissionFileRecord(envelope, "\"etag-native\"")));

        var auditStore = Substitute.For<ISubmissionAuditStore>();
        auditStore.AppendAsync(Arg.Any<SubmissionAuditEntry>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result<string>.Success("audit/entry.json")));

        var useCase = new GetSubmissionFileUseCase(
            subInfra,
            evalService,
            fileStore,
            Options.Create(new FileManagementOptions { ReadAuditMode = auditMode }),
            new GetSubmissionFileUseCaseInstrumentation(NullLogger<GetSubmissionFileUseCase>.Instance));

        var decorated = new ExecutionScopeDecorator<GetSubmissionFileResult, GetSubmissionFileRequest>(
            useCase,
            [new SubmissionExecutionAuditSink(auditStore)],
            auditStore,
            ProcessInstrumentation);

        var result = await decorated.ExecuteAsync(new GetSubmissionFileRequest(
            session.SubmissionId,
            envelope.FileId,
            IfNoneMatch: sendMatchingETag ? "\"etag-native\"" : null));

        result.IsSuccess.Should().BeTrue();
        result.Value.IsNotModified.Should().Be(sendMatchingETag);
        result.Value.RetryAfterSeconds.Should().Be(3);

        await auditStore.Received(expectedAuditWrites)
            .AppendAsync(Arg.Any<SubmissionAuditEntry>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteSubmissionFileUseCase_Should_Reject_Finalised_And_Delete_Draft_Binary_With_ETag()
    {
        // Finalised returns 403 Submission.AlreadyFinalised
        var finalised = SubmissionSession.Create("survey", 1);
        finalised.Finalise("urn=1/schema=survey/v=1/sub/");

        var subInfra = Substitute.For<ISubmissionInfrastructure>();
        subInfra.GetSessionAsync(finalised.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(finalised));

        var fileStore = Substitute.For<ISubmissionFileStore>();
        var landingStore = Substitute.For<ILandingBlobStore>();
        var bookmarkStore = Substitute.For<IWorkflowBookmarkStore>();
        var evalService = Substitute.For<ISubmissionEvaluationService>();

        var useCase = new DeleteSubmissionFileUseCase(
            subInfra,
            evalService,
            fileStore,
            landingStore,
            bookmarkStore,
            Options.Create(new FileManagementOptions()),
            new DeleteSubmissionFileUseCaseInstrumentation(NullLogger<DeleteSubmissionFileUseCase>.Instance));

        var finalisedResult = await useCase.ExecuteAsync(new DeleteSubmissionFileRequest(finalised.SubmissionId, Guid.CreateVersion7()));
        finalisedResult.IsFailure.Should().BeTrue();
        finalisedResult.Error.Type.Should().Be(ErrorType.Forbidden);
        finalisedResult.Error.Code.Should().Be("Submission.AlreadyFinalised");

        // Draft deletes Core binary + transitions envelope under ETag
        var draft = SubmissionSession.Create("survey", 1);
        var now = DateTimeOffset.UtcNow;
        var readyEnvelope = SubmissionFileEnvelope.Create(
            draft.SubmissionId, "org-1", "a.pdf", "a.pdf", ".pdf", "application/pdf", 500, now, now.AddMinutes(15), "sub/file");
        readyEnvelope.MarkReady(now, 500, "application/pdf", "abc123", "sub/files/content/file");

        subInfra.GetSessionAsync(draft.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(draft));
        fileStore.GetEnvelopeAsync(draft.SubmissionId, readyEnvelope.FileId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionFileRecord?>.Success(new SubmissionFileRecord(readyEnvelope, "\"etag-ready\"")));
        fileStore.DeleteContentAsync(draft.SubmissionId, readyEnvelope.FileId, Arg.Any<CancellationToken>())
            .Returns(Result<bool>.Success(true));
        fileStore.SaveEnvelopeAsync(Arg.Any<SubmissionFileEnvelope>(), "\"etag-ready\"", Arg.Any<CancellationToken>())
            .Returns(call => Result<SubmissionFileRecord>.Success(
                new SubmissionFileRecord(call.ArgAt<SubmissionFileEnvelope>(0), "\"etag-deleted\"")));
        bookmarkStore.GetAsync(PipelineNames.FileUploadPreflight, readyEnvelope.FileId.ToString(), Arg.Any<CancellationToken>())
            .Returns(Result<WorkflowBookmarkRecord?>.Success(null));

        var deleteResult = await useCase.ExecuteAsync(new DeleteSubmissionFileRequest(draft.SubmissionId, readyEnvelope.FileId));

        deleteResult.IsSuccess.Should().BeTrue();
        deleteResult.Value.BinaryDeleted.Should().BeTrue();
        deleteResult.Value.File.Status.Key.Should().Be(SubmissionFileStatus.Deleted);
    }

    [Fact]
    public async Task DownloadSubmissionFileContentUseCase_Should_Gate_By_Options_And_Stream_Ready_Bytes()
    {
        var draft = SubmissionSession.Create("survey", 1);
        var now = DateTimeOffset.UtcNow;
        var readyEnvelope = SubmissionFileEnvelope.Create(
            draft.SubmissionId, "org-1", "plan.pdf", "plan.pdf", ".pdf", "application/pdf", 12, now, now.AddMinutes(15), "sub/f");
        readyEnvelope.MarkReady(now, 12, "application/pdf", "deadbeef", "sub/files/content/f");

        var subInfra = Substitute.For<ISubmissionInfrastructure>();
        subInfra.GetSessionAsync(draft.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(draft));

        var evalService = Substitute.For<ISubmissionEvaluationService>();
        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.GetEnvelopeAsync(draft.SubmissionId, readyEnvelope.FileId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionFileRecord?>.Success(new SubmissionFileRecord(readyEnvelope, "\"e1\"")));

        // Default disabled -> 403 File.DownloadDisabled
        var disabledUseCase = new DownloadSubmissionFileContentUseCase(
            subInfra,
            evalService,
            fileStore,
            Options.Create(new FileManagementOptions()),
            new DownloadSubmissionFileContentUseCaseInstrumentation(NullLogger<DownloadSubmissionFileContentUseCase>.Instance));

        var disabledRes = await disabledUseCase.ExecuteAsync(new DownloadSubmissionFileContentRequest(draft.SubmissionId, readyEnvelope.FileId));
        disabledRes.IsFailure.Should().BeTrue();
        disabledRes.Error.Type.Should().Be(ErrorType.Forbidden);
        disabledRes.Error.Code.Should().Be("File.DownloadDisabled");

        // Enabled -> streams clean bytes
        await using var payloadStream = new MemoryStream(Encoding.UTF8.GetBytes("%PDF-1.7 OK\n"));
        fileStore.OpenContentReadAsync(draft.SubmissionId, readyEnvelope.FileId, "plan.pdf", "application/pdf", Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionFileContentStream>.Success(
                new SubmissionFileContentStream(payloadStream, "application/pdf", payloadStream.Length, "plan.pdf", "\"c1\"")));

        var enabledUseCase = new DownloadSubmissionFileContentUseCase(
            subInfra,
            evalService,
            fileStore,
            Options.Create(new FileManagementOptions { Download = new FileDownloadOptions { Enabled = true, DraftOnly = true } }),
            new DownloadSubmissionFileContentUseCaseInstrumentation(NullLogger<DownloadSubmissionFileContentUseCase>.Instance));

        var okRes = await enabledUseCase.ExecuteAsync(new DownloadSubmissionFileContentRequest(draft.SubmissionId, readyEnvelope.FileId));
        okRes.IsSuccess.Should().BeTrue();
        okRes.Value.ContentStream.FileName.Should().Be("plan.pdf");
        okRes.Value.ContentStream.ContentType.Should().Be("application/pdf");
    }

    [Fact]
    public async Task GetSubmissionStatusUseCase_Should_Populate_FilesSummary_Across_All_Paths_And_Block_On_Pending_Files()
    {
        var now = DateTimeOffset.UtcNow;
        var fileOptions = Options.Create(new FileManagementOptions { BlockOnPendingFiles = true });

        // 1. No-draft-yet path still populates FilesSummary
        var noDraftSession = SubmissionSession.Create("survey", 1);
        var pendingEnvelope = SubmissionFileEnvelope.Create(
            noDraftSession.SubmissionId, "org-1", "photo.jpg", "photo.jpg", ".jpg", "image/jpeg",
            1024, now, now.AddMinutes(15), "sub/f1");
        pendingEnvelope.MarkScanning(now);

        var fileStore = Substitute.For<ISubmissionFileStore>();
        fileStore.ListEnvelopesAsync(noDraftSession.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyList<SubmissionFileRecord>>.Success([new SubmissionFileRecord(pendingEnvelope, "\"e1\"")]));

        var readinessEvaluator = new SubmissionFileReadinessEvaluator(fileStore, fileOptions);

        var subInfra = Substitute.For<ISubmissionInfrastructure>();
        subInfra.GetSessionAsync(noDraftSession.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(noDraftSession));

        var evalService = Substitute.For<ISubmissionEvaluationService>();
        evalService.LoadDraftInventoryAsync(noDraftSession.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(new SubmissionDraftInventory([], 0, null));
        evalService.AssembleStoredDraftAsync(noDraftSession.SubmissionId, Arg.Any<SubmissionDraftInventory>(), Arg.Any<CancellationToken>())
            .Returns(Result<string>.Failure(Error.NotFound(ErrorCodes.PayloadNotFound)));
        evalService.IsMissingDraftError(Arg.Any<Error>()).Returns(true);
        evalService.ResolveSchemaForSessionAsync(noDraftSession, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(CreateSchemaWithFilePolicy(new SchemaFilePolicy { Enabled = true })));

        var statusUseCase = new GetSubmissionStatusUseCase(
            subInfra,
            evalService,
            new GetSubmissionStatusUseCaseInstrumentation(NullLogger<GetSubmissionStatusUseCase>.Instance),
            readinessEvaluator);

        var noDraftRes = await statusUseCase.ExecuteAsync(new GetSubmissionStatusRequest(noDraftSession.SubmissionId));
        noDraftRes.IsSuccess.Should().BeTrue();
        noDraftRes.Value.FilesSummary.Should().NotBeNull();
        noDraftRes.Value.FilesSummary!.FilesEnabled.Should().BeTrue();
        noDraftRes.Value.FilesSummary.ScanningCount.Should().Be(1);
        noDraftRes.Value.FilesSummary.HasBlockingPendingFiles.Should().BeTrue();
        noDraftRes.Value.IsReadyToFinalise.Should().BeFalse();

        // 2. Finalised path reads manifest.json and populates FilesSummary
        var finalisedSession = SubmissionSession.Create("survey", 1);
        finalisedSession.Finalise("urn=1/schema=survey/v=1/sub/");

        subInfra.GetSessionAsync(finalisedSession.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSession>.Success(finalisedSession));
        evalService.LoadDraftInventoryAsync(finalisedSession.SubmissionId, Arg.Any<CancellationToken>())
            .Returns(new SubmissionDraftInventory([], 1, now));
        evalService.ResolveSchemaForSessionAsync(finalisedSession, Arg.Any<CancellationToken>())
            .Returns(Result<ResolvedSchema>.Success(CreateSchemaWithFilePolicy(new SchemaFilePolicy { Enabled = true })));
        fileStore.ReadManifestAsync(finalisedSession.ProcessedBundlePrefix!, Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionFileManifest?>.Success(new SubmissionFileManifest
            {
                SubmissionId = finalisedSession.SubmissionId,
                SchemaName = "survey",
                SchemaVersion = 1,
                FinalisedAtUtc = now,
                Files =
                [
                    new PromotedSubmissionFileEntry
                    {
                        FileId = Guid.CreateVersion7(),
                        FileName = "site.pdf",
                        Extension = ".pdf",
                        ContentType = "application/pdf",
                        ActualSizeBytes = 4096,
                        Sha256 = "abc",
                        RelativePath = "files/site.pdf",
                        PromotedAtUtc = now
                    }
                ]
            }));

        var finalisedRes = await statusUseCase.ExecuteAsync(new GetSubmissionStatusRequest(finalisedSession.SubmissionId));
        finalisedRes.IsSuccess.Should().BeTrue();
        finalisedRes.Value.FilesSummary.Should().NotBeNull();
        finalisedRes.Value.FilesSummary!.PromotedCount.Should().Be(1);
        finalisedRes.Value.FilesSummary.TotalReadyBytes.Should().Be(4096);
    }
}
