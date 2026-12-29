using System.Text.Json.Nodes;
using AwesomeAssertions;
using Azure.Storage.Blobs;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Infrastructure.Persistence;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Infrastructure.Workflow.ReferenceData;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Builders.Contracts;
using EstateDataCollection.Tests.Common.Extensions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Edc;

public sealed class EdcOdcsContractParserAndReferenceDataTests
{
    [Fact]
    public void OdcsContractParser_Should_Parse_Full_NonCcd_Contract_And_Emit_Full_JsonSchema_Constraints()
    {
        // Arrange
        var parser = EdcTestDataLoader.CreateParser();
        var yaml = EdcSurveyV1ContractBuilder.BuildNonCcdOdcsYaml();

        // Act
        var parsed = parser.Parse(yaml).ShouldSucceed();

        // Assert — identity & metadata
        parsed.ContractId.Should().Be("edc-nonccd");
        parsed.Name.Should().Contain("Non-CCD proforma v2.0");
        parsed.Version.Should().Be("2.0.0");
        parsed.MatchedDialectId.Should().Be(EdcSurveyEnvelopeV1Dialect.Id);

        var edc = parsed.DialectAttachments.GetEdcContract();
        edc.Should().NotBeNull();
        edc!.ContractId.Should().Be("edc-nonccd");
        edc.Collection.Id.Should().Be("EDC-NONCCD");
        edc.RootLevel.Should().Be("ESTABLISHMENT");
        edc.Envelope.SchemaVersion.Should().Be("1.1.0");
        edc.Envelope.RuleEngine.Should().Be("cel");
        edc.LocationLevels.Should().HaveCount(7);
        edc.Sections.Should().HaveCount(5);
        edc.Questions.Should().HaveCount(22);
        edc.RefDataLists.Should().HaveCount(7);
        edc.EvidenceTags.Should().Contain(["Material safety issue", "Priority issue", "RAAC", "Structural element type Photo", "Structural safety issue"]);
        edc.HasNonStandardDateFormat.Should().BeTrue("ODCS declares format: yyyy-MM-dd on valueDate");
        edc.DeclaredEnvelopeProperties.Should().Contain(["submissionId", "collectionId", "contractId", "contractVersion", "schemaVersion", "status", "createdAt", "submittedAt", "submittedBy", "rootEntityId", "entities", "answerSets", "evidence", "validationResults"]);

        // Text-type COLLECTION-RULES must not leak into executable BusinessRule list
        parsed.ExtractedRules.Should().NotContain(r => r.Id == "COLLECTION-RULES");
        parsed.ExtractedRules.Should().Contain(r => r.Id == "STR-SUB-COLLECTION");
        parsed.ExtractedRules.Should().Contain(r => r.Id == "STR-ENTITY-TAGS");
        parsed.ExtractedRules.Should().Contain(r => r.Id == "STR-ANSWER-VALUE-TYPE");
        parsed.ExtractedRules.Should().Contain(r => r.Id == "STR-EVIDENCE-LINK");

        // Generated JSON Schema preserves logicalTypeOptions, additionalProperties:false, format:"date", and answer allOf/oneOf
        var schemaRoot = JsonNode.Parse(parsed.GeneratedSchemaJson)!.AsObject();
        schemaRoot["additionalProperties"]!.GetValue<bool>().Should().BeFalse();

        var props = schemaRoot["properties"]!.AsObject();
        props["contractId"]!["maxLength"]!.GetValue<int>().Should().Be(128);
        props["entities"]!["minItems"]!.GetValue<int>().Should().Be(1);

        var answerProps = props["answerSets"]!["items"]!["properties"]!["answers"]!["items"]!["properties"]!.AsObject();
        answerProps["valueDate"]!["format"]!.GetValue<string>().Should().Be("date");
        answerProps["valueDate"]!["type"]!.GetValue<string>().Should().Be("string");
        answerProps["valueCodes"]!["uniqueItems"]!.GetValue<bool>().Should().BeTrue();
        answerProps["valueCodes"]!["minItems"]!.GetValue<int>().Should().Be(1);
        answerProps["valueParts"]!["additionalProperties"]!.GetValue<bool>().Should().BeTrue();

        var answerSchema = props["answerSets"]!["items"]!["properties"]!["answers"]!["items"]!.AsObject();
        answerSchema["allOf"].Should().NotBeNull("answer must enforce isUnknown vs oneOf value* constraint");

        var evidenceItemProps = props["evidence"]!["items"]!["properties"]!.AsObject();
        evidenceItemProps["sizeBytes"]!["minimum"]!.GetValue<int>().Should().Be(1);
        evidenceItemProps["location"]!["properties"]!["latitude"]!["minimum"]!.GetValue<int>().Should().Be(-90);
        evidenceItemProps["location"]!["properties"]!["latitude"]!["maximum"]!.GetValue<int>().Should().Be(90);

        // RawContractMap must have hydrated defaults for CEL and strip platform-control keys
        edc.RawContractMap.ContainsKey("collection").Should().BeTrue();
        edc.RawContractMap.ContainsKey("questions").Should().BeTrue();
        edc.RawContractMap.ContainsKey("workflowPolicy").Should().BeFalse();
        edc.RawContractMap.ContainsKey("filePolicy").Should().BeFalse();
    }

    [Fact]
    public void OdcsContractParser_Should_Parse_PreSurvey_Contract_And_Companion_ReferenceData()
    {
        // Arrange
        var parser = EdcTestDataLoader.CreateParser();

        // Act
        var parsed = parser.Parse(EdcSurveyV1ContractBuilder.BuildPreSurveyOdcsYaml()).ShouldSucceed();
        var refAttachments = parser.ParseReferenceData(EdcSurveyV1ContractBuilder.PreSurveyReferenceDataYaml).ShouldSucceed();

        // Assert
        parsed.ContractId.Should().Be("edc-nonccd-pre-survey");
        var edc = parsed.DialectAttachments.GetEdcContract();
        edc.Should().NotBeNull();
        edc!.PreSurvey.Should().NotBeNull();
        edc.Questions.Count.Should().BeLessThan(EdcTestDataLoader.NonCcdContract.Questions.Count);

        var refData = refAttachments.GetEdcReferenceData();
        refData.Should().NotBeNull();
        refData!.ContractId.Should().Be("edc-nonccd-pre-survey");
        refData.RawSha256.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void EdcCollectionContract_WithReferenceData_Should_Merge_External_Lists_And_ElementCatalogue()
    {
        // Arrange
        var parser = EdcTestDataLoader.CreateParser();
        var externalRefYaml = """
            kind: EdcReferenceData
            contractId: edc-nonccd
            contractVersion: "2.0.0"
            collectionId: EDC-NONCCD
            elementCatalogue:
              schemes:
                - code: CDR
                  name: Condition Data Review
              elements:
                - code: CDR-WALL-01
                  name: External Wall
                  scheme: CDR
                  active: true
            refDataLists:
              - id: CDR_ELEMENT
                name: CDR Element
                values:
                  - code: EXT_WALL
                    label: External Wall
                    active: true
            """;

        var refData = parser.ParseReferenceData(externalRefYaml).ShouldSucceed().GetEdcReferenceData()!;
        var baseContract = EdcTestDataLoader.NonCcdContract;

        // Act
        var merged = baseContract.WithReferenceData(refData);

        // Assert
        merged.ElementCatalogue.Should().ContainSingle(e => e.Code == "CDR-WALL-01");
        var cdrElement = merged.FindRefDataList("CDR_ELEMENT");
        cdrElement.Should().NotBeNull();
        cdrElement!.Values.Should().ContainSingle(v => v.Code == "EXT_WALL" && v.Active);
    }

    [Fact]
    public void OdcsContractParser_Should_Derive_FilePolicy_Categories_From_EvidenceTags_When_Enabled()
    {
        // Arrange — build contract with enabled filePolicy inside customProperties
        var yaml = EdcSurveyV1ContractBuilder.BuildNonCcdOdcsYaml(includeEnabledFilePolicy: true);
        var parser = EdcTestDataLoader.CreateParser();

        // Act
        var parsed = parser.Parse(yaml).ShouldSucceed();

        // Assert
        parsed.FilePolicy.Should().NotBeNull();
        parsed.FilePolicy!.Enabled.Should().BeTrue();
        parsed.FilePolicy.Categories.Should().NotBeNull();
        parsed.FilePolicy.Categories!.Select(c => c.Name)
            .Should().Contain(["Material safety issue", "Priority issue", "RAAC", "Structural element type Photo", "Structural safety issue"]);
    }

    [Fact]
    public void DraftSchemaBlobPathParser_Should_Ignore_ReferenceData_Sidecar_Blobs()
    {
        DraftSchemaBlobPathParser.IsIgnoredCompanionBlob("nonccd.reference-data.yaml", ".error.json").Should().BeTrue();
        DraftSchemaBlobPathParser.IsIgnoredCompanionBlob("nonccd.reference-data.yml", ".error.json").Should().BeTrue();
        DraftSchemaBlobPathParser.IsIgnoredCompanionBlob("nonccd.odcs.yaml", ".error.json").Should().BeFalse();
        DraftSchemaBlobPathParser.TryParseDraftBlobPathConvention("nonccd.odcs.yaml", out var group, out var name, out _, out _, out _).Should().BeTrue();
        name.Should().Be("nonccd");
        group.Should().Be(ContractGroupNames.Default);
    }

    [Fact]
    public async Task BlobReferenceDataProvider_Should_Load_Yaml_ReferenceData_Alongside_Json()
    {
        // Arrange
        var tempDir = Path.Combine(Path.GetTempPath(), $"edc-refdata-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "nonccd.reference-data.yaml"),
                EdcSurveyV1ContractBuilder.NonCcdReferenceDataYaml);
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "sample-lookup.json"),
                """{"codes":["A","B"]}""");

            var blobService = Substitute.For<BlobServiceClient>();
            var cache = new MemoryCache(new MemoryCacheOptions());
            var repoOpts = Options.Create(new BlobSubmissionRepositoryOptions { ReferenceDataContainerName = string.Empty });
            var valOpts = Options.Create(new ValidationOptions { ReferenceDataLocalPath = tempDir, ReferenceDataCacheSeconds = 0 });
            var provider = new BlobReferenceDataProvider(blobService, cache, repoOpts, valOpts);

            var meta = new SchemaMetadataBuilder().WithName("edc-nonccd").WithVersion(1).Build();

            // Act
            var result = await provider.GetReferenceDatasetsAsync(meta, CancellationToken.None);

            // Assert
            result.IsSuccess.Should().BeTrue();
            result.Value.Should().ContainKey("nonccd.reference-data");
            result.Value["nonccd.reference-data"]!["contractId"]!.GetValue<string>().Should().Be("edc-nonccd");
            result.Value.Should().ContainKey("sample_lookup");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
