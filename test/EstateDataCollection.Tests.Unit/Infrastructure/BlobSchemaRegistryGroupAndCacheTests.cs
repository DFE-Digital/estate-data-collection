using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Common.Fixtures;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Infrastructure;

public sealed class BlobSchemaRegistryGroupAndCacheTests
{
    private static readonly DateTimeOffset Now = new(2025, 6, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ResolveActiveSchemaAsync_With_Submission_GroupFilter_Should_Ignore_Active_QaIngest_Schema_And_Return_NotFound()
    {
        // Arrange
        var qaIngestMeta = new SchemaMetadataBuilder()
            .WithName("school-survey")
            .WithVersion(1)
            .WithGroup(TestContractGroups.InternalGoverned)
            .WithSemanticVersion("1.0.0")
            .WithSchema(JsonSchemaFixtures.ValidV1Schema)
            .WithEffectiveFrom(Now.AddDays(-5))
            .Build();

        var (registry, _, _) = CreateRegistryWithBlobs(new Dictionary<string, string>
        {
            ["school-survey/v1.schema.json"] = qaIngestMeta.RawJsonSchema,
            ["school-survey/v1.meta.json"] = JsonSerializer.Serialize(qaIngestMeta)
        });

        // Act
        var result = await registry.ResolveActiveSchemaAsync(
            "school-survey",
            Now,
            groupFilter: ContractGroupNames.Submission,
            CancellationToken.None);

        // Assert
        var error = result.ShouldFailWith(ErrorCodes.SchemaNotFound.GetName());
        error.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public async Task ResolveActiveSchemaAsync_With_Submission_GroupFilter_Should_Resolve_Submission_Version_Ignoring_Higher_Active_QaIngest_Version()
    {
        // Arrange
        var submissionV1 = new SchemaMetadataBuilder()
            .WithName("school-survey")
            .WithVersion(1)
            .WithGroup(ContractGroupNames.Submission)
            .WithSemanticVersion("1.0.0")
            .WithSchema(JsonSchemaFixtures.ValidV1Schema)
            .WithEffectiveFrom(Now.AddDays(-10))
            .Build();

        var qaIngestV2 = new SchemaMetadataBuilder()
            .WithName("school-survey")
            .WithVersion(2)
            .WithGroup(TestContractGroups.InternalGoverned)
            .WithSemanticVersion("2.0.0")
            .WithSchema(JsonSchemaFixtures.ValidV2SchemaWithoutCapacity)
            .WithEffectiveFrom(Now.AddDays(-2))
            .Build();

        var (registry, _, _) = CreateRegistryWithBlobs(new Dictionary<string, string>
        {
            ["school-survey/v1.schema.json"] = submissionV1.RawJsonSchema,
            ["school-survey/v1.meta.json"] = JsonSerializer.Serialize(submissionV1),
            ["school-survey/v2.schema.json"] = qaIngestV2.RawJsonSchema,
            ["school-survey/v2.meta.json"] = JsonSerializer.Serialize(qaIngestV2)
        });

        // Act
        var submissionResolved = (await registry.ResolveActiveSchemaAsync(
            "school-survey",
            Now,
            groupFilter: "  SUBMISSION  ",
            CancellationToken.None)).ShouldSucceed();

        var qaResolved = (await registry.ResolveActiveSchemaAsync(
            "school-survey",
            Now,
            groupFilter: TestContractGroups.InternalGoverned,
            CancellationToken.None)).ShouldSucceed();

        // Assert
        submissionResolved.Metadata.Version.Should().Be(1);
        submissionResolved.Metadata.Group.Should().Be(ContractGroupNames.Submission);

        qaResolved.Metadata.Version.Should().Be(2);
        qaResolved.Metadata.Group.Should().Be(TestContractGroups.InternalGoverned);
    }

    [Fact]
    public async Task ResolveActiveSchemaAsync_V1_Fallback_Should_Enforce_GroupFilter_When_ListSchemas_Returns_Empty()
    {
        // Arrange — container listing returns empty (triggering explicit v1 fallback), while v1 blobs exist in qa-ingest
        var qaIngestV1 = new SchemaMetadataBuilder()
            .WithName("legacy-fallback-survey")
            .WithVersion(1)
            .WithGroup(TestContractGroups.InternalGoverned)
            .WithSemanticVersion("1.0.0")
            .WithSchema(JsonSchemaFixtures.ValidV1Schema)
            .WithEffectiveFrom(Now.AddDays(-3))
            .Build();

        var (registry, _, _) = CreateRegistryWithBlobs(
            blobs: new Dictionary<string, string>
            {
                ["legacy-fallback-survey/v1.schema.json"] = qaIngestV1.RawJsonSchema,
                ["legacy-fallback-survey/v1.meta.json"] = JsonSerializer.Serialize(qaIngestV1)
            },
            listedBlobNames: []);

        // Act
        var submissionResult = await registry.ResolveActiveSchemaAsync(
            "legacy-fallback-survey",
            Now,
            groupFilter: ContractGroupNames.Submission,
            CancellationToken.None);

        var qaResult = (await registry.ResolveActiveSchemaAsync(
            "legacy-fallback-survey",
            Now,
            groupFilter: TestContractGroups.InternalGoverned,
            CancellationToken.None)).ShouldSucceed();

        // Assert
        var error = submissionResult.ShouldFailWith(ErrorCodes.SchemaNotFound.GetName());
        error.Type.Should().Be(ErrorType.NotFound);

        qaResult.Metadata.Version.Should().Be(1);
        qaResult.Metadata.Group.Should().Be(TestContractGroups.InternalGoverned);
    }

    [Fact]
    public async Task GetExplicitSchemaAsync_CacheMiss_Mutation_Should_Not_Poison_Subsequent_CacheHits()
    {
        // Arrange
        var storedMetadata = CreateRichValidatedMetadata();
        var (registry, _, downloadCounts) = CreateRegistryWithBlobs(new Dictionary<string, string>
        {
            ["estate-survey/v1.schema.json"] = storedMetadata.RawJsonSchema,
            ["estate-survey/v1.meta.json"] = JsonSerializer.Serialize(storedMetadata)
        });

        // Act — 1. Cache miss: mutate lifecycle state, identifier config, and validation policy (including nested JSON settings)
        var missResult = (await registry.GetExplicitSchemaAsync("estate-survey", 1, CancellationToken.None)).ShouldSucceed();

        var missStepSettings = missResult.Metadata.ValidationPolicy!.Steps[WorkflowStepIds.CdeViewEnrichment].Settings!;
        (missStepSettings["dataset"] as JsonObject)!["name"] = "poisoned-on-miss";
        missResult.Metadata.ScheduleActivation(Now.AddDays(-1));
        missResult.Metadata.Retire();
        missResult.Metadata.ConfigureIdentifier(SchemaIdentifierConfig.Disabled());
        missResult.Metadata.ConfigureValidationPolicy(new SchemaValidationPolicy
        {
            FailOnMinimumSeverity = RuleSeverity.Warning
        });

        // Act — 2. Cache hit
        var hitResult = (await registry.GetExplicitSchemaAsync("estate-survey", 1, CancellationToken.None)).ShouldSucceed();

        // Assert — cache hit was served from memory and remains completely unpoisoned
        downloadCounts["estate-survey/v1.meta.json"].Should().Be(1, "second call must be served from cache");
        hitResult.Metadata.Should().NotBeSameAs(missResult.Metadata);
        hitResult.Metadata.State.Should().Be(SchemaLifecycleState.Validated);
        hitResult.Metadata.EffectiveFromUtc.Should().BeNull();
        hitResult.Metadata.EffectiveToUtc.Should().BeNull();
        hitResult.Metadata.IdentifierConfig.Should().NotBeNull();
        hitResult.Metadata.IdentifierConfig!.Type.Should().Be("URN");
        hitResult.Metadata.IdentifierConfig.JsonPointer.Should().Be("/urn");
        hitResult.Metadata.IdentifierConfig.Required.Should().BeTrue();
        hitResult.Metadata.ValidationPolicy.Should().NotBeNull();
        hitResult.Metadata.ValidationPolicy!.FailOnMinimumSeverity.Should().Be(RuleSeverity.Error);
        hitResult.Metadata.ValidationPolicy.Steps[WorkflowStepIds.CdeViewEnrichment].Settings!["dataset"]!["name"]!
            .GetValue<string>()
            .Should().Be("schools");
    }

    [Fact]
    public async Task GetExplicitSchemaAsync_CacheHit_Mutation_Should_Not_Poison_Subsequent_CacheHits()
    {
        // Arrange
        var storedMetadata = CreateRichValidatedMetadata();
        var (registry, _, downloadCounts) = CreateRegistryWithBlobs(new Dictionary<string, string>
        {
            ["estate-survey/v1.schema.json"] = storedMetadata.RawJsonSchema,
            ["estate-survey/v1.meta.json"] = JsonSerializer.Serialize(storedMetadata)
        });

        // Populate cache via initial miss
        _ = (await registry.GetExplicitSchemaAsync("estate-survey", 1, CancellationToken.None)).ShouldSucceed();

        // Act — 1. First cache hit: mutate everything on returned Metadata
        var firstHit = (await registry.GetExplicitSchemaAsync("estate-survey", 1, CancellationToken.None)).ShouldSucceed();
        var firstHitSettings = firstHit.Metadata.ValidationPolicy!.Steps[WorkflowStepIds.CdeViewEnrichment].Settings!;
        (firstHitSettings["dataset"] as JsonObject)!["name"] = "poisoned-on-hit";
        firstHit.Metadata.ScheduleActivation(Now.AddDays(-2), Now.AddDays(5));
        firstHit.Metadata.Retire();
        firstHit.Metadata.ConfigureIdentifier(new SchemaIdentifierConfig
        {
            Type = "UKPRN",
            JsonPointer = "/ukprn",
            Required = false
        });
        firstHit.Metadata.ConfigureValidationPolicy(new SchemaValidationPolicy
        {
            FailOnMinimumSeverity = RuleSeverity.Info
        });

        // Act — 2. Second cache hit
        var secondHit = (await registry.GetExplicitSchemaAsync("estate-survey", 1, CancellationToken.None)).ShouldSucceed();

        // Assert
        downloadCounts["estate-survey/v1.meta.json"].Should().Be(1, "both subsequent calls must be cache hits");
        secondHit.Metadata.Should().NotBeSameAs(firstHit.Metadata);
        secondHit.Metadata.State.Should().Be(SchemaLifecycleState.Validated);
        secondHit.Metadata.EffectiveFromUtc.Should().BeNull();
        secondHit.Metadata.EffectiveToUtc.Should().BeNull();
        secondHit.Metadata.IdentifierConfig.Should().NotBeNull();
        secondHit.Metadata.IdentifierConfig!.Type.Should().Be("URN");
        secondHit.Metadata.IdentifierConfig.JsonPointer.Should().Be("/urn");
        secondHit.Metadata.ValidationPolicy.Should().NotBeNull();
        secondHit.Metadata.ValidationPolicy!.FailOnMinimumSeverity.Should().Be(RuleSeverity.Error);
        secondHit.Metadata.ValidationPolicy.Steps[WorkflowStepIds.CdeViewEnrichment].Settings!["dataset"]!["name"]!
            .GetValue<string>()
            .Should().Be("schools");
    }

    private static SchemaMetadata CreateRichValidatedMetadata()
    {
        return new SchemaMetadataBuilder()
            .WithName("estate-survey")
            .WithVersion(1)
            .WithGroup(ContractGroupNames.Submission)
            .WithSemanticVersion("1.0.0")
            .WithSchema(JsonSchemaFixtures.ValidV1Schema)
            .Unscheduled()
            .WithUrnPointer("/urn", required: true)
            .WithValidationPolicy(new SchemaValidationPolicy
            {
                FailOnMinimumSeverity = RuleSeverity.Error,
                Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
                {
                    [WorkflowStepIds.CdeViewEnrichment] = new(
                        enabled: true,
                        operations: ["SubmissionFinalise"],
                        settings: new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["dataset"] = JsonNode.Parse("""{"name":"schools"}""")
                        })
                }
            })
            .Build();
    }

    private static (BlobSchemaRegistry Registry, IMemoryCache Cache, Dictionary<string, int> DownloadCounts)
        CreateRegistryWithBlobs(
            IReadOnlyDictionary<string, string> blobs,
            IReadOnlyCollection<string>? listedBlobNames = null)
    {
        var blobServiceClient = Substitute.For<BlobServiceClient>();
        var containerClient = Substitute.For<BlobContainerClient>();
        var rawResponse = Substitute.For<Response>();
        var downloadCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        blobServiceClient.GetBlobContainerClient("schemas").Returns(containerClient);
        containerClient.ExistsAsync(Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(true, rawResponse));

        var effectiveListedNames = listedBlobNames ?? blobs.Keys.ToArray();

        containerClient.GetBlobsAsync(
                Arg.Any<BlobTraits>(),
                Arg.Any<BlobStates>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                var prefix = callInfo.ArgAt<string?>(2);
                var items = effectiveListedNames
                    .Where(name => string.IsNullOrEmpty(prefix) || name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Select(name => BlobsModelFactory.BlobItem(name: name))
                    .ToArray();
                return AsyncPageable<BlobItem>.FromPages([Page<BlobItem>.FromValues(items, null, rawResponse)]);
            });

        containerClient.GetBlobClient(Arg.Any<string>())
            .Returns(callInfo =>
            {
                var blobName = callInfo.Arg<string>();
                var client = Substitute.For<BlobClient>();
                if (blobs.TryGetValue(blobName, out var content))
                {
                    client.ExistsAsync(Arg.Any<CancellationToken>())
                        .Returns(Response.FromValue(true, rawResponse));
                    client.DownloadContentAsync(Arg.Any<CancellationToken>())
                        .Returns(_ =>
                        {
                            downloadCounts[blobName] = downloadCounts.GetValueOrDefault(blobName) + 1;
                            return Response.FromValue(
                                BlobsModelFactory.BlobDownloadResult(BinaryData.FromString(content)),
                                rawResponse);
                        });
                }
                else
                {
                    client.ExistsAsync(Arg.Any<CancellationToken>())
                        .Returns(Response.FromValue(false, rawResponse));
                }

                return client;
            });

        var cache = new MemoryCache(new MemoryCacheOptions());
        var registry = new BlobSchemaRegistry(
            blobServiceClient,
            Options.Create(new BlobSchemaRegistryOptions()),
            cache,
            TestInstrumentation.BlobSchemaRegistry,
            new OdcsContractParser());

        return (registry, cache, downloadCounts);
    }
}
