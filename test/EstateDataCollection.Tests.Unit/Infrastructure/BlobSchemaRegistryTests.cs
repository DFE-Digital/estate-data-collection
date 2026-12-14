using AwesomeAssertions;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Infrastructure;

public class BlobSchemaRegistryTests
{
    private const string SharedIdV1Schema = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "$id": "https://education.gov.uk/schemas/edc/shared-id-regression.schema.json",
      "type": "object",
      "additionalProperties": false,
      "required": ["urn"],
      "properties": {
        "urn": { "$ref": "#/$defs/urnType" }
      },
      "$defs": {
        "urnType": { "type": "integer", "minimum": 100000 }
      }
    }
    """;

    private const string SharedIdV2Schema = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "$id": "https://education.gov.uk/schemas/edc/shared-id-regression.schema.json",
      "type": "object",
      "additionalProperties": false,
      "required": ["urn", "siteCode"],
      "properties": {
        "urn": { "$ref": "#/$defs/urnType" },
        "siteCode": { "type": "string", "minLength": 1 }
      },
      "$defs": {
        "urnType": { "type": "integer", "minimum": 100000 }
      }
    }
    """;

    [Fact]
    public async Task ListSchemasAsync_When_Multiple_Versions_Share_Same_Schema_Id_Should_Succeed_Without_Global_Registry_Collision()
    {
        var (registry, _) = CreateRegistryWithBlobs(new Dictionary<string, string>
        {
            ["estate-survey/v1.schema.json"] = SharedIdV1Schema,
            ["estate-survey/v2.schema.json"] = SharedIdV2Schema
        });

        var schemas = (await registry.ListSchemasAsync()).ShouldSucceed();

        schemas.Should().HaveCount(2);
        schemas.Select(s => (s.Name, s.Version)).Should().Equal(
            ("estate-survey", 1),
            ("estate-survey", 2));
    }

    [Fact]
    public async Task GetExplicitSchemaAsync_When_Reloaded_After_Cache_Eviction_Should_Recompile_Schema_With_Same_Id_And_Validate()
    {
        var (registry, cache) = CreateRegistryWithBlobs(new Dictionary<string, string>
        {
            ["estate-survey/v1.schema.json"] = SharedIdV1Schema,
            ["estate-survey/v2.schema.json"] = SharedIdV2Schema
        });

        var firstLoad = (await registry.GetExplicitSchemaAsync("estate-survey", 1)).ShouldSucceed();

        // Simulate cache expiry or cache invalidation after metadata update
        cache.Remove("schema:estate-survey:v1");

        var secondLoad = (await registry.GetExplicitSchemaAsync("estate-survey", 1)).ShouldSucceed();
        var v2Load = (await registry.GetExplicitSchemaAsync("estate-survey", 2)).ShouldSucceed();

        var validator = TestValidationFactory.CreateJsonSchemaValidator();

        (await validator.ValidateAsync("""{"urn":123456}""", firstLoad.Schema)).ShouldSucceed().IsValid.Should().BeTrue();
        (await validator.ValidateAsync("""{"urn":123456}""", secondLoad.Schema)).ShouldSucceed().IsValid.Should().BeTrue();
        (await validator.ValidateAsync("""{"urn":123456}""", v2Load.Schema)).ShouldSucceed().IsValid.Should().BeFalse();
        (await validator.ValidateAsync("""{"urn":123456,"siteCode":"SITE-1"}""", v2Load.Schema)).ShouldSucceed().IsValid.Should().BeTrue();
    }

    private static (BlobSchemaRegistry Registry, IMemoryCache Cache) CreateRegistryWithBlobs(
        IReadOnlyDictionary<string, string> blobs)
    {
        var blobServiceClient = Substitute.For<BlobServiceClient>();
        var containerClient = Substitute.For<BlobContainerClient>();
        var rawResponse = Substitute.For<Response>();

        blobServiceClient.GetBlobContainerClient("schemas").Returns(containerClient);
        containerClient.ExistsAsync(Arg.Any<CancellationToken>())
            .Returns(Response.FromValue(true, rawResponse));

        var blobItems = blobs.Keys
            .Select(name => BlobsModelFactory.BlobItem(name: name))
            .ToArray();

        containerClient.GetBlobsAsync(
                Arg.Any<BlobTraits>(),
                Arg.Any<BlobStates>(),
                Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => AsyncPageable<BlobItem>.FromPages([Page<BlobItem>.FromValues(blobItems, null, rawResponse)]));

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
                        .Returns(_ => Response.FromValue(
                            BlobsModelFactory.BlobDownloadResult(BinaryData.FromString(content)),
                            rawResponse));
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

        return (registry, cache);
    }
}
