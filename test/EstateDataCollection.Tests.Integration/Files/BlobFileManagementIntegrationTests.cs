using System.Net;
using System.Text;
using AwesomeAssertions;
using EstateDataCollection.Application;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Files.DeleteSubmissionFile;
using EstateDataCollection.Application.UseCases.Files.GetSubmissionFile;
using EstateDataCollection.Application.UseCases.Files.InitFileUpload;
using EstateDataCollection.Application.UseCases.Files.ListSubmissionFiles;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using EstateDataCollection.Infrastructure;
using EstateDataCollection.Infrastructure.Persistence.Files;
using EstateDataCollection.Tests.Integration.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace EstateDataCollection.Tests.Integration.Files;

[Collection("AzuriteCollection")]
public sealed class BlobFileManagementIntegrationTests(AzuriteFixture fixture) : IAsyncLifetime
{
    private readonly string _runSuffix = Guid.NewGuid().ToString("N")[..10];
    private string LandingContainerName => $"test-{_runSuffix}-landing";
    private string BookmarksContainerName => $"test-{_runSuffix}-bookmarks";

    private ServiceProvider _provider = null!;

    private sealed class TestingHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "EstateDataCollection.Tests.Integration";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    public async Task InitializeAsync()
    {
        await fixture.Client.GetBlobContainerClient(LandingContainerName).CreateIfNotExistsAsync();
        await fixture.Client.GetBlobContainerClient(BookmarksContainerName).CreateIfNotExistsAsync();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:BlobStorage"] = fixture.ConnectionString,
                ["ConnectionStrings:LandingBlobStorage"] = fixture.ConnectionString,
                ["Blob:Schema:ContainerName"] = fixture.SchemasContainerName,
                ["Blob:Schema:DraftContainerName"] = fixture.DraftSchemasContainerName,
                ["Blob:Submission:PayloadContainerName"] = fixture.PayloadsContainerName,
                ["Blob:Submission:ProcessedContainerName"] = fixture.ProcessedContainerName,
                ["Blob:Submission:WorkflowBookmarksContainerName"] = BookmarksContainerName,
                ["Blob:Landing:ContainerName"] = LandingContainerName,
                ["Files:Provider"] = nameof(FileStorageProviderKind.AzureBlob),
                ["Files:SasExpiryMinutes"] = "15",
                ["Files:ScanTimeoutMinutes"] = "30",
                ["CdeView:Provider"] = "Null"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<IHostEnvironment>(new TestingHostEnvironment());
        services.AddApplication();
        services.AddDomain();
        services.AddInfrastructure(config);
        services.AddPublicFileStorage(config);

        _provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    public async Task DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }

        foreach (var container in new[] { LandingContainerName, BookmarksContainerName })
        {
            try
            {
                await fixture.Client.GetBlobContainerClient(container).DeleteIfExistsAsync();
            }
            catch
            {
                // Best-effort cleanup of ephemeral test containers
            }
        }
    }

    [Fact]
    public async Task BlobSubmissionFileStore_Should_Enforce_ETag_Concurrency_And_Stamp_Blob_Metadata()
    {
        using var scope = _provider.CreateScope();
        var fileStore = scope.ServiceProvider.GetRequiredService<ISubmissionFileStore>();
        var submissionId = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;

        var envelope = SubmissionFileEnvelope.Create(
            submissionId: submissionId,
            ownerOrgKey: "org-test",
            originalFileName: "floorplan.pdf",
            sanitisedFileName: "floorplan.pdf",
            extension: ".pdf",
            declaredContentType: "application/pdf",
            declaredSizeBytes: 5120,
            createdAtUtc: now,
            uploadExpiresAtUtc: now.AddMinutes(15),
            landingBlobName: $"{submissionId}/blob");

        // Create succeeds
        var created = await fileStore.SaveEnvelopeAsync(envelope, expectedETag: null);
        created.IsSuccess.Should().BeTrue();
        created.Value.ETag.Should().NotBeNullOrWhiteSpace();

        // Duplicate create fails with 409 Conflict (IfNoneMatch = *)
        var duplicate = await fileStore.SaveEnvelopeAsync(envelope, expectedETag: null);
        duplicate.IsFailure.Should().BeTrue();
        duplicate.Error.Type.Should().Be(ErrorType.Conflict);

        // Verify O(1) blob metadata stamped on Core envelope blob
        var metaBlob = fixture.Client
            .GetBlobContainerClient(fixture.PayloadsContainerName)
            .GetBlobClient($"{submissionId}/files/meta/{envelope.FileId}.json");
        var props = await metaBlob.GetPropertiesAsync();
        props.Value.Metadata.Should().ContainKey(BlobSubmissionFileStore.FileStatusMetadataKey)
            .WhoseValue.Should().Be(nameof(SubmissionFileStatus.AwaitingUpload));
        props.Value.Metadata.Should().ContainKey(BlobSubmissionFileStore.FileSizeBytesMetadataKey)
            .WhoseValue.Should().Be("5120");

        // Conditional update with matching ETag succeeds
        envelope.MarkScanning(now.AddSeconds(10));
        var updated = await fileStore.SaveEnvelopeAsync(envelope, created.Value.ETag);
        updated.IsSuccess.Should().BeTrue();
        updated.Value.ETag.Should().NotBe(created.Value.ETag);

        // Conditional update with stale ETag fails with 409 Conflict (412 Precondition Failed)
        var stale = await fileStore.SaveEnvelopeAsync(envelope, created.Value.ETag);
        stale.IsFailure.Should().BeTrue();
        stale.Error.Type.Should().Be(ErrorType.Conflict);
    }

    [Fact]
    public async Task InitUpload_Real_Sas_Put_To_Azurite_And_Delete_Should_Persist_Bookmark_Upload_Bytes_And_Clean_Up()
    {
        using var scope = _provider.CreateScope();
        var schemaRegistry = scope.ServiceProvider.GetRequiredService<ISchemaRegistry>();
        var submissions = scope.ServiceProvider.GetRequiredService<ISubmissionInfrastructure>();
        var initUseCase = scope.ServiceProvider.GetRequiredService<IUseCase<InitFileUploadResult, InitFileUploadRequest>>();
        var listUseCase = scope.ServiceProvider.GetRequiredService<IUseCase<ListSubmissionFilesResult, ListSubmissionFilesRequest>>();
        var getUseCase = scope.ServiceProvider.GetRequiredService<IUseCase<GetSubmissionFileResult, GetSubmissionFileRequest>>();
        var deleteUseCase = scope.ServiceProvider.GetRequiredService<IUseCase<DeleteSubmissionFileResult, DeleteSubmissionFileRequest>>();
        var bookmarkStore = scope.ServiceProvider.GetRequiredService<IWorkflowBookmarkStore>();
        var landingStore = scope.ServiceProvider.GetRequiredService<ILandingBlobStore>();

        // 1. Save an active schema with FilePolicy enabled
        var schemaName = $"file-it-{_runSuffix}";
        var metadata = SchemaMetadata.CreateDraft(
            schemaName,
            1,
            "{\"type\":\"object\",\"properties\":{\"urn\":{\"type\":\"integer\"}}}",
            filePolicy: new SchemaFilePolicy
            {
                Enabled = true,
                AllowedExtensions = [".pdf"],
                MaxFileSizeMb = 5
            });
        metadata.MarkValidated();
        metadata.ScheduleActivation(DateTimeOffset.UtcNow.AddMinutes(-5));
        (await schemaRegistry.SaveSchemaAsync(metadata)).IsSuccess.Should().BeTrue();

        // 2. Create draft submission session
        var session = SubmissionSession.Create(schemaName, 1);
        (await submissions.CreateSessionAsync(session)).IsSuccess.Should().BeTrue();

        // 3. Initiate file upload (preflight pipeline -> bookmark -> Azurite Shared Key SAS -> permanent envelope)
        var pdfBytes = Encoding.UTF8.GetBytes("%PDF-1.7\n%Azurite real SAS PUT integration test\n");
        var initResult = await initUseCase.ExecuteAsync(new InitFileUploadRequest(
            SubmissionId: session.SubmissionId,
            FileName: "Survey Evidence.pdf",
            ContentType: "application/pdf",
            SizeBytes: pdfBytes.Length));

        initResult.IsSuccess.Should().BeTrue();
        var fileId = initResult.Value.File.FileId;
        initResult.Value.File.FileName.Should().Be("Survey_Evidence.pdf");
        initResult.Value.UploadHttpMethod.Should().Be("PUT");

        // Verify durable workflow suspension bookmark exists in Azurite
        var expectedBookmarkKey = FileAwaitExternalScanWorkflowStep.BuildCorrelationKey(session.SubmissionId, fileId);
        var bookmark = await bookmarkStore.GetAsync(PipelineNames.FileUploadPreflight, expectedBookmarkKey);
        bookmark.IsSuccess.Should().BeTrue();
        bookmark.Value.Should().NotBeNull();
        bookmark.Value!.Bookmark.Status.Should().Be(WorkflowBookmarkStatus.Suspended);

        // 4. Perform real HTTP PUT straight to Azurite using the minted SAS URL + required headers
        using var httpClient = new HttpClient();
        using var putRequest = new HttpRequestMessage(HttpMethod.Put, initResult.Value.UploadUrl)
        {
            Content = new ByteArrayContent(pdfBytes)
        };
        foreach (var (headerKey, headerValue) in initResult.Value.RequiredHeaders)
        {
            putRequest.Headers.TryAddWithoutValidation(headerKey, headerValue);
        }

        var putResponse = await httpClient.SendAsync(putRequest);
        putResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        var landingBlobName = landingStore.BuildLandingBlobName(session.SubmissionId, fileId);
        (await landingStore.LandingBlobExistsAsync(landingBlobName)).Value.Should().BeTrue();

        // 5. Verify conditional GET 304 on List and Get endpoints
        var listFirst = await listUseCase.ExecuteAsync(new ListSubmissionFilesRequest(session.SubmissionId));
        listFirst.IsSuccess.Should().BeTrue();
        listFirst.Value.Files.Should().ContainSingle(f => f.FileId == fileId);
        listFirst.Value.IsNotModified.Should().BeFalse();

        var listConditional = await listUseCase.ExecuteAsync(
            new ListSubmissionFilesRequest(session.SubmissionId, IfNoneMatch: listFirst.Value.ETag));
        listConditional.IsSuccess.Should().BeTrue();
        listConditional.Value.IsNotModified.Should().BeTrue();

        var getFirst = await getUseCase.ExecuteAsync(new GetSubmissionFileRequest(session.SubmissionId, fileId));
        getFirst.IsSuccess.Should().BeTrue();
        var getConditional = await getUseCase.ExecuteAsync(
            new GetSubmissionFileRequest(session.SubmissionId, fileId, IfNoneMatch: getFirst.Value.ETag));
        getConditional.IsSuccess.Should().BeTrue();
        getConditional.Value.IsNotModified.Should().BeTrue();

        // 6. Delete file on draft submission -> deletes Landing blob, marks envelope Deleted, cancels bookmark
        var deleteResult = await deleteUseCase.ExecuteAsync(new DeleteSubmissionFileRequest(session.SubmissionId, fileId));
        deleteResult.IsSuccess.Should().BeTrue();
        deleteResult.Value.BinaryDeleted.Should().BeTrue();
        deleteResult.Value.File.Status.Key.Should().Be(SubmissionFileStatus.Deleted);

        (await landingStore.LandingBlobExistsAsync(landingBlobName)).Value.Should().BeFalse();

        var cancelledBookmark = await bookmarkStore.GetAsync(PipelineNames.FileUploadPreflight, expectedBookmarkKey);
        cancelledBookmark.IsSuccess.Should().BeTrue();
        cancelledBookmark.Value!.Bookmark.Status.Should().Be(WorkflowBookmarkStatus.Cancelled);
    }
}
