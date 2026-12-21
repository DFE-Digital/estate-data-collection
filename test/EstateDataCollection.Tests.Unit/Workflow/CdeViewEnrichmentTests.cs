using System.Text.Json.Nodes;
using AwesomeAssertions;
using Azure.Storage.Blobs;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Cde;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Cde;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure;
using EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;
using EstateDataCollection.Infrastructure.Workflow.Cde;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using EstateDataCollection.Infrastructure.Workflow.ReferenceData;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Workflow;

public sealed class CdeViewEnrichmentTests
{
    private const string SimpleSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object",
      "required": ["urn", "siteCode"],
      "properties": {
        "urn": { "type": "string" },
        "siteCode": { "type": "string" }
      }
    }
    """;

    [Fact]
    public async Task PureNullObjectProviders_Should_Return_Polymorphic_Empty_Or_Unconfigured_Results()
    {
        // Act & Assert — NullCdeViewProvider
        var cdeRes = (await NullCdeViewProvider.Instance.QueryViewAsync(
            new CdeViewQueryRequest("cde.gold.estate_sites"))).ShouldSucceed();
        await using (cdeRes)
        {
            cdeRes.Status.Should().Be(CdeViewResponseStatus.Unconfigured);
            cdeRes.Dataset.Should().BeNull();
        }

        // Act & Assert — NullIdentifierIndexRepository
        var indexEntries = (await NullIdentifierIndexRepository.Instance.GetEntriesAsync("URN", "100001")).ShouldSucceed();
        indexEntries.Should().BeEmpty();
        var upsert = await NullIdentifierIndexRepository.Instance.UpsertEntryAsync(
            "URN",
            "100001",
            new IdentifierIndexEntry(Guid.NewGuid(), "test", 1, SubmissionLifecycleState.Draft, DateTimeOffset.UtcNow, "p"));
        upsert.IsSuccess.Should().BeTrue();
        var sibling = (await NullIdentifierIndexRepository.Instance.ReadSiblingPayloadAsync(
            new IdentifierIndexEntry(Guid.NewGuid(), "test", 1, SubmissionLifecycleState.Draft, DateTimeOffset.UtcNow, "p"))).ShouldSucceed();
        sibling.Should().BeNull();

        // Act & Assert — NullReferenceDataProvider
        var meta = new SchemaMetadataBuilder().Build();
        var refData = (await NullReferenceDataProvider.Instance.GetReferenceDatasetsAsync(meta)).ShouldSucceed();
        refData.Should().BeEmpty();
    }

    [Fact]
    public async Task CdeViewEnrichmentWorkflowStep_Should_Be_Disabled_By_Default()
    {
        // Arrange
        var provider = Substitute.For<ICdeViewProvider>();
        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(engines: [TestValidationFactory.CreateCelEngine()]),
            cdeViewProvider: provider);

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .Build();

        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":"012345","siteCode":"SITE-A"}""",
            pipelineName: PipelineNames.SubmissionFinalise);

        // Act
        var report = (await runner.RunAsync(context)).ShouldSucceed();

        // Assert
        report.IsSuccessful().Should().BeTrue();
        await provider.DidNotReceive().QueryViewAsync(Arg.Any<CdeViewQueryRequest>(), Arg.Any<CancellationToken>());
        context.TryGetItem<CdeViewResultsContextItem>(out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("Skip", 0, true)]
    [InlineData("Warn", 1, true)]
    [InlineData("Fail", 1, false)]
    public async Task CdeViewEnrichmentWorkflowStep_With_NullProvider_Should_Honour_OnUnavailable_Policy(
        string onUnavailable,
        int expectedIssueCount,
        bool expectedIsSuccessful)
    {
        // Arrange
        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(engines: [TestValidationFactory.CreateCelEngine()]),
            cdeViewProvider: NullCdeViewProvider.Instance);

        var viewsSetting = JsonNode.Parse($$"""
        [
          {
            "alias": "estate_sites",
            "viewAddress": "cde.gold.estate_sites",
            "onUnavailable": "{{onUnavailable}}"
          }
        ]
        """)!;

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .ConfigureMetadata(m => m
                .WithIdentifierConfig(new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true })
                .WithValidationPolicy(new SchemaValidationPolicy
                {
                    Steps = new Dictionary<string, WorkflowStepPolicy>
                    {
                        [WorkflowStepIds.CdeViewEnrichment] = new(
                            enabled: true,
                            settings: new Dictionary<string, JsonNode?> { [CdeViewEnrichmentWorkflowStep.ViewsSettingKey] = viewsSetting })
                    }
                }))
            .Build();

        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":"012345","siteCode":"SITE-A"}""",
            pipelineName: PipelineNames.SubmissionFinalise);

        // Act
        var report = (await runner.RunAsync(context)).ShouldSucceed();

        // Assert
        report.IsSuccessful().Should().Be(expectedIsSuccessful);
        (report.AllIssues ?? []).Where(i => i.RuleId == "CdeView.Unavailable.estate_sites").Should().HaveCount(expectedIssueCount);
    }

    [Fact]
    public async Task CdeViewEnrichmentWorkflowStep_Should_Inject_Offline_AmbientFixtures_Cde_When_Provider_Unconfigured()
    {
        // Arrange
        var rules = new QualityRulesBuilder()
            .AddCelRule(
                "CDE-SITE-CHECK",
                "/",
                "siteCode must exist in CDE estate_sites",
                "this.siteCode in ambient.cde.estate_sites.map(r, r.site_code)")
            .BuildList();

        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(engines: [TestValidationFactory.CreateCelEngine()]),
            cdeViewProvider: NullCdeViewProvider.Instance);

        var viewsSetting = JsonNode.Parse("""
        [
          {
            "alias": "estate_sites",
            "viewAddress": "cde.gold.estate_sites",
            "onUnavailable": "Fail"
          }
        ]
        """)!;

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .ConfigureMetadata(m => m
                .WithIdentifierConfig(new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true })
                .WithValidationPolicy(new SchemaValidationPolicy
                {
                    Steps = new Dictionary<string, WorkflowStepPolicy>
                    {
                        [WorkflowStepIds.CdeViewEnrichment] = new(
                            enabled: true,
                            settings: new Dictionary<string, JsonNode?> { [CdeViewEnrichmentWorkflowStep.ViewsSettingKey] = viewsSetting })
                    }
                }))
            .WithRules(rules)
            .Build();

        var fixtures = new Dictionary<string, JsonNode?>
        {
            ["cde"] = JsonNode.Parse("""{ "estate_sites": [{ "site_code": "SITE-A" }] }""")
        };

        var context = new WorkflowContext(
            WorkflowOperationKind.SchemaVerify,
            schema,
            """{"urn":"012345","siteCode":"SITE-A"}""",
            ambientFixtures: fixtures,
            pipelineName: PipelineNames.SchemaVerify);

        // Act
        var report = (await runner.RunAsync(context)).ShouldSucceed();

        // Assert — fixture satisfied alias so Fail policy did not fire and CEL rule passed
        report.IsSuccessful().Should().BeTrue();
        context.TryGetItem<CdeViewResultsContextItem>(out var cdeResults).Should().BeTrue();
        cdeResults!.Views["estate_sites"].RowCount.Should().Be(1);
    }

    [Fact]
    public async Task CdeViewEnrichmentWorkflowStep_Offline_Fixtures_Should_Take_Precedence_Over_Live_Provider()
    {
        // Arrange
        var provider = Substitute.For<ICdeViewProvider>();
        var viewsSetting = JsonNode.Parse("""
        [
          {
            "alias": "estate_sites",
            "viewAddress": "cde.gold.estate_sites",
            "onUnavailable": "Fail"
          }
        ]
        """)!;

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .ConfigureMetadata(m => m
                .WithIdentifierConfig(new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true })
                .WithValidationPolicy(new SchemaValidationPolicy
                {
                    Steps = new Dictionary<string, WorkflowStepPolicy>
                    {
                        [WorkflowStepIds.CdeViewEnrichment] = new(
                            enabled: true,
                            settings: new Dictionary<string, JsonNode?> { [CdeViewEnrichmentWorkflowStep.ViewsSettingKey] = viewsSetting })
                    }
                }))
            .Build();

        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(engines: [TestValidationFactory.CreateCelEngine()]),
            cdeViewProvider: provider);

        var fixtures = new Dictionary<string, JsonNode?>
        {
            ["cde"] = JsonNode.Parse("""{ "estate_sites": [{ "site_code": "FIXTURE-ONLY" }] }""")
        };

        var context = new WorkflowContext(
            WorkflowOperationKind.SchemaVerify,
            schema,
            """{"urn":"012345","siteCode":"FIXTURE-ONLY"}""",
            ambientFixtures: fixtures,
            pipelineName: PipelineNames.SchemaVerify);

        // Act
        var report = (await runner.RunAsync(context)).ShouldSucceed();

        // Assert
        report.IsSuccessful().Should().BeTrue();
        await provider.DidNotReceive().QueryViewAsync(Arg.Any<CdeViewQueryRequest>(), Arg.Any<CancellationToken>());
        context.TryGetItem<CdeViewResultsContextItem>(out var cdeResults).Should().BeTrue();
        cdeResults!.Views["estate_sites"].RowCount.Should().Be(1);
        cdeResults.Views["estate_sites"].ViewAddress.Should().Be("fixture:estate_sites");
    }

    [Fact]
    public async Task CdeViewEnrichmentWorkflowStep_When_View_Exceeds_MaxMaterializedRows_Should_Cap_And_Log_Warning()
    {
        // Arrange
        var rows = Enumerable.Range(1, 5)
            .Select(i => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?> { ["site_code"] = $"SITE-{i}" })
            .ToArray();

        var dataset = new InMemoryCdeDataset([new CdeViewColumn("site_code")], rows);
        var provider = Substitute.For<ICdeViewProvider>();
        provider.QueryViewAsync(Arg.Any<CdeViewQueryRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<CdeViewResponse>.Success(CdeViewResponse.Found("cde.gold.estate_sites", dataset)));

        var logger = new CapturingLogger<CdeViewEnrichmentWorkflowStep>();
        var instrumentation = new CdeViewEnrichmentInstrumentation(logger);
        var cdeOptions = Options.Create(new CdeViewOptions { MaxMaterializedRows = 3 });
        var step = new CdeViewEnrichmentWorkflowStep(provider, cdeOptions, instrumentation);

        var viewsSetting = JsonNode.Parse("""
        [
          {
            "alias": "estate_sites",
            "viewAddress": "cde.gold.estate_sites",
            "filters": { "urn": "$identifier.value", "requested_site": "$.siteCode" }
          }
        ]
        """)!;

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .ConfigureMetadata(m => m
                .WithIdentifierConfig(new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true })
                .WithValidationPolicy(new SchemaValidationPolicy
                {
                    Steps = new Dictionary<string, WorkflowStepPolicy>
                    {
                        [WorkflowStepIds.CdeViewEnrichment] = new(
                            enabled: true,
                            settings: new Dictionary<string, JsonNode?> { [CdeViewEnrichmentWorkflowStep.ViewsSettingKey] = viewsSetting })
                    }
                }))
            .Build();

        var runner = new WorkflowRunner(
            [
                new JsonSchemaWorkflowStep(TestValidationFactory.CreateJsonSchemaValidator()),
                new IdentifierExtractionWorkflowStep(),
                step,
                new QualityRulesWorkflowStep(TestValidationFactory.CreateQualityRuleCoordinator(engines: [TestValidationFactory.CreateCelEngine()]))
            ],
            TestValidationFactory.CreatePipelineRegistry(),
            TestInstrumentation.ProcessExecution);

        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":"012345","siteCode":"SITE-2"}""",
            pipelineName: PipelineNames.SubmissionFinalise);

        // Act
        var report = (await runner.RunAsync(context)).ShouldSucceed();

        // Assert
        report.IsSuccessful().Should().BeTrue();
        context.TryGetItem<CdeViewResultsContextItem>(out var cdeResults).Should().BeTrue();
        var loaded = cdeResults!.Views["estate_sites"];
        loaded.RowCount.Should().Be(3);
        loaded.WasTruncated.Should().BeTrue();

        // Verify filter expressions ($identifier.value and $.siteCode) were resolved
        await provider.Received(1).QueryViewAsync(
            Arg.Is<CdeViewQueryRequest>(r =>
                r.ViewAddress == "cde.gold.estate_sites" &&
                r.ResolvedFilters != null &&
                r.ResolvedFilters["urn"] == "012345" &&
                r.ResolvedFilters["requested_site"] == "SITE-2"),
            Arg.Any<CancellationToken>());

        // Verify structured warning log was emitted
        logger.Entries.Should().Contain(e =>
            e.Level == LogLevel.Warning &&
            e.Message.Contains("MaxMaterializedRows", StringComparison.Ordinal) &&
            e.Message.Contains("cde.gold.estate_sites", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BlobStaticCdeViewProvider_From_LocalPath_Should_Stream_Csv_With_LeadingZeros_Filters_And_ColumnMapping()
    {
        // Arrange
        var tempDir = Path.Combine(Path.GetTempPath(), $"edc-cde-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(tempDir, "cde", "gold"));

        try
        {
            var csvPath = Path.Combine(tempDir, "cde", "gold", "estate_sites.csv");
            await File.WriteAllTextAsync(csvPath, """"
            urn,site_id,site_name
            012345,SITE-01,"Oak Primary, North Campus"
            012345,SITE-02,"Oak Primary ""Annexe"""
            999999,SITE-99,Other School
            """");

            // Use a non-configured container name so provider falls back directly to LocalPath
            var blobClient = Substitute.For<BlobServiceClient>();
            var options = Options.Create(new CdeViewOptions
            {
                Provider = CdeViewProviderKind.BlobStatic,
                ContainerName = string.Empty,
                LocalPath = tempDir
            });

            var sut = new BlobStaticCdeViewProvider(
                blobClient,
                options,
                new MemoryCache(new MemoryCacheOptions()));

            // Act
            var response = (await sut.QueryViewAsync(new CdeViewQueryRequest(
                ViewAddress: "cde.gold.estate_sites",
                ResolvedFilters: new Dictionary<string, string> { ["urn"] = "012345" },
                ColumnMapping: new Dictionary<string, string>
                {
                    ["urn"] = "school_urn",
                    ["site_id"] = "code",
                    ["site_name"] = "label"
                }))).ShouldSucceed();

            // Assert
            await using (response)
            {
                response.Status.Should().Be(CdeViewResponseStatus.Found);
                response.Dataset.Should().NotBeNull();
                response.Dataset!.Columns.Select(c => c.Name).Should().ContainInOrder("school_urn", "code", "label");

                var rows = new List<IReadOnlyDictionary<string, object?>>();
                await foreach (var row in response.Dataset.ReadRowsAsync())
                {
                    rows.Add(row);
                }

                rows.Should().HaveCount(2);
                rows[0]["school_urn"].Should().Be("012345"); // Leading zero preserved!
                rows[0]["code"].Should().Be("SITE-01");
                rows[0]["label"].Should().Be("Oak Primary, North Campus");
                rows[1]["code"].Should().Be("SITE-02");
                rows[1]["label"].Should().Be("Oak Primary \"Annexe\"");
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task BlobStaticCdeViewProvider_From_LocalPath_Should_Support_Ndjson_And_Json_Tables()
    {
        // Arrange
        var tempDir = Path.Combine(Path.GetTempPath(), $"edc-cde-json-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempDir, "blocks.ndjson"), """
            {"urn":"100001","block_id":"BLK-1","floors":2}
            {"urn":"100002","block_id":"BLK-2","floors":3}
            """);

            await File.WriteAllTextAsync(Path.Combine(tempDir, "elements.json"), """
            [
              {"urn":"100001","element_id":"EL-1"},
              {"urn":"100001","element_id":"EL-2"}
            ]
            """);

            var sut = new BlobStaticCdeViewProvider(
                Substitute.For<BlobServiceClient>(),
                Options.Create(new CdeViewOptions
                {
                    Provider = CdeViewProviderKind.BlobStatic,
                    ContainerName = string.Empty,
                    LocalPath = tempDir
                }),
                new MemoryCache(new MemoryCacheOptions()));

            // Act — NDJSON with filter
            await using var ndjsonResp = (await sut.QueryViewAsync(new CdeViewQueryRequest(
                "blocks",
                ResolvedFilters: new Dictionary<string, string> { ["urn"] = "100001" }))).ShouldSucceed();
            var ndjsonRows = new List<IReadOnlyDictionary<string, object?>>();
            await foreach (var r in ndjsonResp.Dataset!.ReadRowsAsync())
            {
                ndjsonRows.Add(r);
            }

            // Act — JSON array
            await using var jsonResp = (await sut.QueryViewAsync(new CdeViewQueryRequest("elements"))).ShouldSucceed();
            var jsonRows = new List<IReadOnlyDictionary<string, object?>>();
            await foreach (var r in jsonResp.Dataset!.ReadRowsAsync())
            {
                jsonRows.Add(r);
            }

            // Assert
            ndjsonRows.Should().ContainSingle(r => (string?)r["block_id"] == "BLK-1" && Convert.ToInt64(r["floors"]) == 2L);
            jsonRows.Should().HaveCount(2);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task BlobStaticCdeViewProvider_When_View_Is_Missing_Should_Return_Unavailable_Not_Empty()
    {
        // Arrange
        var tempDir = Path.Combine(Path.GetTempPath(), $"edc-cde-missing-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var sut = new BlobStaticCdeViewProvider(
                Substitute.For<BlobServiceClient>(),
                Options.Create(new CdeViewOptions
                {
                    Provider = CdeViewProviderKind.BlobStatic,
                    ContainerName = string.Empty,
                    LocalPath = tempDir
                }),
                new MemoryCache(new MemoryCacheOptions()));

            // Act
            var response = (await sut.QueryViewAsync(new CdeViewQueryRequest(
                ViewAddress: "cde.gold.does_not_exist"))).ShouldSucceed();

            // Assert
            await using (response)
            {
                response.Status.Should().Be(CdeViewResponseStatus.Unavailable);
                response.Dataset.Should().BeNull();
                response.Message.Should().NotBeNullOrWhiteSpace();
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PayloadEntityEnrichmentWorkflowStep_When_Entity_Ids_Are_Not_Strings_Should_Skip_Rather_Than_Throw()
    {
        // Arrange
        const string payload = """
        {
          "sites": [
            { "id": 100, "name": { "nested": "Main Site" }, "blocks": [{ "id": 200, "name": null }] }
          ],
          "evidence": [{ "id": 300 }]
        }
        """;

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson("""{"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object"}""")
            .ConfigureMetadata(m => m
                .WithIdentifierConfig(new SchemaIdentifierConfig { Required = false })
                .WithValidationPolicy(new SchemaValidationPolicy
                {
                    Steps = new Dictionary<string, WorkflowStepPolicy>
                    {
                        [WorkflowStepIds.PayloadEntityEnrichment] = new(enabled: true)
                    }
                }))
            .Build();

        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(engines: [TestValidationFactory.CreateCelEngine()]));
        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            payload,
            pipelineName: PipelineNames.SubmissionFinalise);

        // Act
        var result = await runner.RunAsync(context);

        // Assert
        result.ShouldSucceed();
        context.TryGetItem<PayloadEntitiesContextItem>(out var extracted).Should().BeTrue();
        extracted!.ValidSiteIds.Should().BeEmpty();
        extracted.ValidBlockIds.Should().BeEmpty();
        extracted.ValidEvidenceIds.Should().BeEmpty();
    }

    [Fact]
    public async Task PayloadEntityEnrichmentWorkflowStep_Should_Be_Disabled_By_Default_And_Extract_All_Estate_Collections_When_Enabled()
    {
        // Arrange
        const string payload = """
        {
          "sites": [
            { "id": "S-1", "name": "Main Site", "blocks": [{ "id": "B-1", "name": "East Wing" }] }
          ],
          "evidence": [{ "id": "EV-1" }]
        }
        """;

        var permissiveSchema = """{"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object"}""";
        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(engines: [TestValidationFactory.CreateCelEngine()]));

        // 1. Default OFF
        var defaultSchema = new ResolvedSchemaBuilder()
            .WithSchemaJson(permissiveSchema)
            .ConfigureMetadata(m => m.WithIdentifierConfig(new SchemaIdentifierConfig { Required = false }))
            .Build();
        var defaultCtx = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            defaultSchema,
            payload,
            pipelineName: PipelineNames.SubmissionFinalise);
        (await runner.RunAsync(defaultCtx)).ShouldSucceed();
        defaultCtx.TryGetItem<PayloadEntitiesContextItem>(out _).Should().BeFalse();
        defaultCtx.AmbientContext.Should().NotContainKey("valid_site_ids");

        // 2. Opted ON
        var optInSchema = new ResolvedSchemaBuilder()
            .WithSchemaJson(permissiveSchema)
            .ConfigureMetadata(m => m
                .WithIdentifierConfig(new SchemaIdentifierConfig { Required = false })
                .WithValidationPolicy(new SchemaValidationPolicy
                {
                    Steps = new Dictionary<string, WorkflowStepPolicy>
                    {
                        [WorkflowStepIds.PayloadEntityEnrichment] = new(enabled: true)
                    }
                }))
            .Build();
        var optInCtx = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            optInSchema,
            payload,
            pipelineName: PipelineNames.SubmissionFinalise);
        (await runner.RunAsync(optInCtx)).ShouldSucceed();

        optInCtx.TryGetItem<PayloadEntitiesContextItem>(out var extracted).Should().BeTrue();
        extracted!.ValidSiteIds.Should().ContainInOrder("S-1", "Main Site");
        extracted.ValidBlockIds.Should().ContainInOrder("B-1", "East Wing");
        extracted.ValidEvidenceIds.Should().ContainSingle().Which.Should().Be("EV-1");
    }

    [Fact]
    public void ContractConsistencyAnalyser_Should_Allow_Cel_Comprehensions_Over_Ambient_Cde_Collections()
    {
        // Arrange
        var analyser = new Application.Validation.Consistency.ContractConsistencyAnalyser();
        var rules = new QualityRulesBuilder()
            .AddCelRule(
                "CDE-SITE-VALID",
                "/",
                "siteCode must match a CDE estate site",
                "this.siteCode in ambient.cde.estate_sites.map(r, r.site_code)")
            .AddCelRule(
                "CDE-MISSING-PAYLOAD-FIELD",
                "/",
                "Non-existent payload field should still be caught",
                "this.nonExistentField in ambient.cde.estate_sites.map(r, r.site_code)")
            .BuildList();

        // Act
        var report = analyser.Analyse(SimpleSchemaJson, rules);

        // Assert
        report.Errors.Should().NotContain(e => e.RuleId == "CDE-SITE-VALID");
        report.Errors.Should().Contain(e => e.RuleId == "CDE-MISSING-PAYLOAD-FIELD");
    }

    [Fact]
    public void AddInfrastructure_Should_Register_Concrete_Blob_Providers_And_Select_CdeViewProvider_By_Config()
    {
        // Arrange — default config (CdeView:Provider omitted => Null)
        var defaultConfig = new ConfigurationBuilder().Build();
        var defaultServices = new ServiceCollection();
        defaultServices.AddSingleton<IConfiguration>(defaultConfig);
        defaultServices.AddLogging();
        defaultServices.AddInfrastructure(defaultConfig);

        using (var provider = defaultServices.BuildServiceProvider())
        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IIdentifierIndexRepository>()
                .Should().BeOfType<BlobIdentifierIndexRepository>();
            scope.ServiceProvider.GetRequiredService<IReferenceDataProvider>()
                .Should().BeOfType<BlobReferenceDataProvider>();
            scope.ServiceProvider.GetRequiredService<ICdeViewProvider>()
                .Should().BeSameAs(NullCdeViewProvider.Instance);
        }

        // Arrange — BlobStatic configured
        var staticConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{CdeViewOptions.SectionName}:{nameof(CdeViewOptions.Provider)}"] = nameof(CdeViewProviderKind.BlobStatic)
            })
            .Build();
        var staticServices = new ServiceCollection();
        staticServices.AddSingleton<IConfiguration>(staticConfig);
        staticServices.AddLogging();
        staticServices.AddInfrastructure(staticConfig);

        using (var provider = staticServices.BuildServiceProvider())
        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ICdeViewProvider>()
                .Should().BeOfType<BlobStaticCdeViewProvider>();
        }
    }

    [Fact]
    public void AddCdeViewProvider_When_Configured_Value_Is_Unsupported_Will_Always_Return_A_Null_Provider()
    {
        // Arrange
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["CdeView:Provider"] = "999" })
            .Build();
        var services = new ServiceCollection();
        services.AddCdeViewProvider(config);

        // Assert
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<ICdeViewProvider>()
            .Should().BeOfType<NullCdeViewProvider>();
    }

    [Fact]
    public async Task BlobStaticCdeViewProvider_Path_Traversal_Address_Should_Return_Unavailable()
    {
        // Arrange
        var tempDir = Path.Combine(Path.GetTempPath(), $"edc-cde-traversal-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var sut = new BlobStaticCdeViewProvider(
                Substitute.For<BlobServiceClient>(),
                Options.Create(new CdeViewOptions
                {
                    Provider = CdeViewProviderKind.BlobStatic,
                    ContainerName = string.Empty,
                    LocalPath = tempDir
                }),
                new MemoryCache(new MemoryCacheOptions()));

            // Act
            var response = (await sut.QueryViewAsync(new CdeViewQueryRequest(
                ViewAddress: "../../etc/passwd"))).ShouldSucceed();

            // Assert
            await using (response)
            {
                response.Status.Should().Be(CdeViewResponseStatus.Unavailable);
                response.Dataset.Should().BeNull();
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AddNullWorkflowProviders_Should_Fallback_To_NullObjects_Without_Overriding_Existing_Registrations()
    {
        // Arrange
        var customIndexRepo = Substitute.For<IIdentifierIndexRepository>();
        var services = new ServiceCollection();
        services.AddSingleton(customIndexRepo);
        services.AddNullWorkflowProviders();

        // Act & Assert
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IIdentifierIndexRepository>().Should().BeSameAs(customIndexRepo);
        provider.GetRequiredService<IReferenceDataProvider>().Should().BeSameAs(NullReferenceDataProvider.Instance);
        provider.GetRequiredService<ICdeViewProvider>().Should().BeSameAs(NullCdeViewProvider.Instance);
    }

    private sealed class InMemoryCdeDataset(
        IReadOnlyList<CdeViewColumn> columns,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows) : ICdeDataset
    {
        public IReadOnlyList<CdeViewColumn> Columns { get; } = columns;

        public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadRowsAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return row;
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
