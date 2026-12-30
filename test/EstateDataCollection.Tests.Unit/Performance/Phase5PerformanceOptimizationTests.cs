using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Persistence;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;
using msOptions = Microsoft.Extensions.Options.Options;

namespace EstateDataCollection.Tests.Unit.Performance;

public sealed class Phase5PerformanceOptimizationTests
{
    [Fact]
    public async Task BlobSubmissionQueryRepository_With_V2_Session_Metadata_Should_List_Without_Downloading_Session_Blobs()
    {
        var submissionId = Guid.CreateVersion7();
        var createdAt = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

        var sessionBlobItem = BlobsModelFactory.BlobItem(
            name: $"{submissionId}/session.json",
            metadata: new Dictionary<string, string>
            {
                ["meta_v"] = "2",
                ["submission_id"] = submissionId.ToString(),
                ["schema_name"] = "edc-survey",
                ["schema_version"] = "3",
                ["created_at_utc"] = createdAt.ToString("O"),
                ["is_finalised"] = "false",
                ["owner_org_key"] = "so-fast-path",
                ["identifier_type"] = "URN",
                ["identifier_value"] = "104521"
            });

        var container = Substitute.For<BlobContainerClient>();
        container.ExistsAsync(Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(true, Substitute.For<Response>()));
        container.GetBlobsAsync(
                Arg.Any<BlobTraits>(),
                Arg.Any<BlobStates>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(AsyncPageable<BlobItem>.FromPages([Page<BlobItem>.FromValues([sessionBlobItem], null, Substitute.For<Response>())]));

        var serviceClient = Substitute.For<BlobServiceClient>();
        serviceClient.GetBlobContainerClient("payloads").Returns(container);

        var sut = new BlobSubmissionQueryRepository(
            serviceClient,
            msOptions.Create(new BlobSubmissionRepositoryOptions { PayloadContainerName = "payloads" }),
            new BlobSubmissionQueryRepositoryInstrumentation(NullLogger<BlobSubmissionQueryRepository>.Instance));

        var listResult = await sut.ListSubmissionsAsync(ownerOrgKey: "so-fast-path");

        listResult.IsSuccess.Should().BeTrue();
        listResult.Value.Should().ContainSingle();
        var summary = listResult.Value[0];
        summary.SubmissionId.Should().Be(submissionId);
        summary.SchemaName.Should().Be("edc-survey");
        summary.SchemaVersion.Should().Be(3);
        summary.OwnerOrgKey.Should().Be("so-fast-path");
        summary.IdentifierValue.Should().Be("104521");

        // Zero BlobClient downloads should have been requested for v2 metadata sessions!
        container.DidNotReceive().GetBlobClient(Arg.Any<string>());
    }

    [Fact]
    public async Task BlobSubmissionQueryRepository_ListSubmissionsPageAsync_Should_Delegate_To_Enabled_ReadIndex()
    {
        var readIndex = Substitute.For<ISubmissionReadIndex>();
        readIndex.IsEnabled.Returns(true);
        var expectedPage = new SubmissionSummaryPage([], 42, Page: 2, PageSize: 10, HasMore: true);
        readIndex.QueryPageAsync(Arg.Any<SubmissionQueryPageRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<SubmissionSummaryPage>.Success(expectedPage));

        var serviceClient = Substitute.For<BlobServiceClient>();
        var sut = new BlobSubmissionQueryRepository(
            serviceClient,
            msOptions.Create(new BlobSubmissionRepositoryOptions()),
            new BlobSubmissionQueryRepositoryInstrumentation(NullLogger<BlobSubmissionQueryRepository>.Instance),
            readIndex);

        var pageResult = await sut.ListSubmissionsPageAsync(new SubmissionQueryPageRequest(Page: 2, PageSize: 10));

        pageResult.IsSuccess.Should().BeTrue();
        pageResult.Value.Should().Be(expectedPage);
        serviceClient.DidNotReceive().GetBlobContainerClient(Arg.Any<string>());
    }

    [Fact]
    public void PayloadContextItem_Should_Parse_Once_And_Reuse_Cached_JsonDocument_And_JsonNode()
    {
        using var item = new PayloadContextItem("""{"urn": 104521, "sites": [{"id": "S1"}]}""");

        item.TryGetOrParseDocument(out var doc1, out var err1).Should().BeTrue();
        item.TryGetOrParseDocument(out var doc2, out var err2).Should().BeTrue();
        err1.Should().BeNull();
        err2.Should().BeNull();
        ReferenceEquals(doc1, doc2).Should().BeTrue();

        item.TryGetOrParseNode(out var node1, out var nErr1).Should().BeTrue();
        item.TryGetOrParseNode(out var node2, out var nErr2).Should().BeTrue();
        nErr1.Should().BeNull();
        nErr2.Should().BeNull();
        ReferenceEquals(node1, node2).Should().BeTrue();
    }

    [Fact]
    public async Task JsonSchemaNetValidator_Should_Validate_Preparsed_JsonElement_Synchronously()
    {
        var schema = JsonSchemaCompiler.Compile("""
        {
          "type": "object",
          "required": ["urn"],
          "properties": { "urn": { "type": "integer" } }
        }
        """);

        var validator = new JsonSchemaNetValidator(
            new JsonSchemaNetValidatorInstrumentation(NullLogger<JsonSchemaNetValidator>.Instance),
            msOptions.Create(new ValidationOptions()));

        using var doc = JsonDocument.Parse("""{"urn": 104521}""");
        var task = validator.ValidateAsync(doc.RootElement, schema);
        task.IsCompletedSuccessfully.Should().BeTrue("synchronous validation should complete without async state-machine overhead");
        var result = await task;
        result.IsSuccess.Should().BeTrue();
        result.Value.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task JsonSchemaNetValidator_Should_Propagate_OperationCanceledException()
    {
        var schema = JsonSchemaCompiler.Compile("""{"type":"object"}""");
        var validator = new JsonSchemaNetValidator(
            new JsonSchemaNetValidatorInstrumentation(NullLogger<JsonSchemaNetValidator>.Instance),
            msOptions.Create(new ValidationOptions()));

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = async () => await validator.ValidateAsync("""{"a":1}""", schema, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
