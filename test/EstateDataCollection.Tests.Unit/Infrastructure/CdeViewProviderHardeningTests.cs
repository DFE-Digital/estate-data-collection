using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Azure.Storage.Blobs;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Cde;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Cde;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Infrastructure.Workflow.Cde;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Infrastructure;

public sealed class CdeViewProviderHardeningTests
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

    private const int CsvMaxRecordLength = 1_048_576;

    [Fact]
    public async Task ICdeDataset_OpenRawStreamAsync_And_ReEnumeration_Should_Read_And_Dispose_Cleanly_For_Csv_And_Json()
    {
        // Arrange
        using var scope = new TempDirectoryScope();
        const string csvContent = "urn,site_id\n012345,SITE-01\n012345,SITE-02\n";
        const string jsonContent = """[{"urn":"012345","site_id":"SITE-01"},{"urn":"012345","site_id":"SITE-02"}]""";
        const string ndjsonContent = "{\"urn\":\"012345\",\"site_id\":\"SITE-01\"}\n{\"urn\":\"012345\",\"site_id\":\"SITE-02\"}\n";

        await File.WriteAllTextAsync(Path.Combine(scope.Path, "sites.csv"), csvContent);
        await File.WriteAllTextAsync(Path.Combine(scope.Path, "sites_array.json"), jsonContent);
        await File.WriteAllTextAsync(Path.Combine(scope.Path, "sites_lines.ndjson"), ndjsonContent);

        var sut = CreateLocalStaticProvider(scope.Path);

        // Act & Assert — DelimitedCsvCdeDataset
        await using (var csvResponse = (await sut.QueryViewAsync(new CdeViewQueryRequest("sites"))).ShouldSucceed())
        {
            csvResponse.Status.Should().Be(CdeViewResponseStatus.Found);
            csvResponse.Dataset.Should().NotBeNull();

            await using (var rawStream = await csvResponse.Dataset!.OpenRawStreamAsync())
            {
                rawStream.Should().NotBeNull();
                using var reader = new StreamReader(rawStream!, Encoding.UTF8, leaveOpen: false);
                var rawText = await reader.ReadToEndAsync();
                rawText.Should().Be(csvContent);
            }

            // Single enumeration (consumes initial stream)
            var firstPass = await ReadAllRowsAsync(csvResponse.Dataset);
            firstPass.Should().HaveCount(2);
            firstPass[0]["urn"].Should().Be("012345");
            firstPass[1]["site_id"].Should().Be("SITE-02");

            // Re-enumeration (opens fresh stream and skips header cleanly)
            var secondPass = await ReadAllRowsAsync(csvResponse.Dataset);
            secondPass.Should().HaveCount(2);
            secondPass[0]["urn"].Should().Be("012345");
            secondPass[1]["site_id"].Should().Be("SITE-02");

            // Raw stream still readable cleanly after re-enumeration
            await using var rawStreamAfter = await csvResponse.Dataset.OpenRawStreamAsync();
            rawStreamAfter.Should().NotBeNull();
            using var readerAfter = new StreamReader(rawStreamAfter!, Encoding.UTF8, leaveOpen: false);
            (await readerAfter.ReadToEndAsync()).Should().Be(csvContent);
        }

        // Act & Assert — JsonCdeDataset (JSON array)
        await using (var jsonResponse = (await sut.QueryViewAsync(new CdeViewQueryRequest("sites_array"))).ShouldSucceed())
        {
            jsonResponse.Status.Should().Be(CdeViewResponseStatus.Found);
            jsonResponse.Dataset.Should().NotBeNull();

            await using (var rawStream = await jsonResponse.Dataset!.OpenRawStreamAsync())
            {
                rawStream.Should().NotBeNull();
                using var reader = new StreamReader(rawStream!, Encoding.UTF8, leaveOpen: false);
                (await reader.ReadToEndAsync()).Should().Be(jsonContent);
            }

            var firstPass = await ReadAllRowsAsync(jsonResponse.Dataset);
            var secondPass = await ReadAllRowsAsync(jsonResponse.Dataset);
            firstPass.Should().HaveCount(2);
            secondPass.Should().HaveCount(2);
            secondPass[0]["site_id"].Should().Be("SITE-01");
        }

        // Act & Assert — JsonCdeDataset (NDJSON)
        await using (var ndjsonResponse = (await sut.QueryViewAsync(new CdeViewQueryRequest("sites_lines"))).ShouldSucceed())
        {
            ndjsonResponse.Status.Should().Be(CdeViewResponseStatus.Found);
            ndjsonResponse.Dataset.Should().NotBeNull();

            await using (var rawStream = await ndjsonResponse.Dataset!.OpenRawStreamAsync())
            {
                rawStream.Should().NotBeNull();
                using var reader = new StreamReader(rawStream!, Encoding.UTF8, leaveOpen: false);
                (await reader.ReadToEndAsync()).Should().Be(ndjsonContent);
            }

            var firstPass = await ReadAllRowsAsync(ndjsonResponse.Dataset);
            var secondPass = await ReadAllRowsAsync(ndjsonResponse.Dataset);
            firstPass.Should().HaveCount(2);
            secondPass.Should().HaveCount(2);
            secondPass[1]["site_id"].Should().Be("SITE-02");
        }
    }

    [Fact]
    public async Task BlobStaticCdeViewProvider_LocalPath_Should_Reject_Sibling_Prefix_Bypass_And_Rooted_Paths()
    {
        // Arrange
        var token = Guid.NewGuid().ToString("N");
        var allowedDir = Path.Combine(Path.GetTempPath(), $"edc-cde-{token}");
        var siblingSecretDir = $"{allowedDir}-secret";
        Directory.CreateDirectory(allowedDir);
        Directory.CreateDirectory(siblingSecretDir);

        try
        {
            var siblingSecretFile = Path.Combine(siblingSecretDir, "secret.csv");
            await File.WriteAllTextAsync(siblingSecretFile, "urn,secret\n012345,TOP-SECRET\n");

            var sut = CreateLocalStaticProvider(allowedDir);
            var siblingName = Path.GetFileName(siblingSecretDir);

            // Act 1 — Sibling-directory prefix bypass attempts
            var siblingRelative = (await sut.QueryViewAsync(
                new CdeViewQueryRequest($"../{siblingName}/secret.csv"))).ShouldSucceed();
            var siblingBackslash = (await sut.QueryViewAsync(
                new CdeViewQueryRequest($"..\\{siblingName}\\secret.csv"))).ShouldSucceed();
            var siblingNoExt = (await sut.QueryViewAsync(
                new CdeViewQueryRequest($"../{siblingName}/secret"))).ShouldSucceed();

            // Act 2 — Rooted absolute paths (including existing file outside LocalPath)
            var rootedExisting = (await sut.QueryViewAsync(
                new CdeViewQueryRequest(siblingSecretFile))).ShouldSucceed();
            var rootedSystemPath = (await sut.QueryViewAsync(
                new CdeViewQueryRequest("/etc/passwd"))).ShouldSucceed();
            var windowsRootedPath = (await sut.QueryViewAsync(
                new CdeViewQueryRequest(@"C:\Windows\System32\drivers\etc\hosts"))).ShouldSucceed();

            // Assert
            await using (siblingRelative)
            await using (siblingBackslash)
            await using (siblingNoExt)
            await using (rootedExisting)
            await using (rootedSystemPath)
            await using (windowsRootedPath)
            {
                siblingRelative.Status.Should().Be(CdeViewResponseStatus.Unavailable);
                siblingRelative.Dataset.Should().BeNull();

                siblingBackslash.Status.Should().Be(CdeViewResponseStatus.Unavailable);
                siblingBackslash.Dataset.Should().BeNull();

                siblingNoExt.Status.Should().Be(CdeViewResponseStatus.Unavailable);
                siblingNoExt.Dataset.Should().BeNull();

                rootedExisting.Status.Should().Be(CdeViewResponseStatus.Unavailable);
                rootedExisting.Dataset.Should().BeNull();

                rootedSystemPath.Status.Should().Be(CdeViewResponseStatus.Unavailable);
                rootedSystemPath.Dataset.Should().BeNull();

                windowsRootedPath.Status.Should().Be(CdeViewResponseStatus.Unavailable);
                windowsRootedPath.Dataset.Should().BeNull();
            }
        }
        finally
        {
            if (Directory.Exists(allowedDir)) Directory.Delete(allowedDir, recursive: true);
            if (Directory.Exists(siblingSecretDir)) Directory.Delete(siblingSecretDir, recursive: true);
        }
    }

    [Fact]
    public async Task BlobStaticCdeViewProvider_Dotted_ViewAddress_With_Explicit_Extension_Should_Resolve_Nested_File()
    {
        // Arrange
        using var scope = new TempDirectoryScope();
        var nestedDir = Path.Combine(scope.Path, "cde", "gold");
        Directory.CreateDirectory(nestedDir);

        await File.WriteAllTextAsync(
            Path.Combine(nestedDir, "estate_sites.csv"),
            "urn,site_id\n012345,SITE-NORTH\n");

        var sut = CreateLocalStaticProvider(scope.Path);

        // Act
        await using var response = (await sut.QueryViewAsync(
            new CdeViewQueryRequest("cde.gold.estate_sites.csv"))).ShouldSucceed();

        // Assert
        response.Status.Should().Be(CdeViewResponseStatus.Found);
        response.Dataset.Should().NotBeNull();

        var rows = await ReadAllRowsAsync(response.Dataset!);
        rows.Should().ContainSingle();
        rows[0]["urn"].Should().Be("012345");
        rows[0]["site_id"].Should().Be("SITE-NORTH");
    }

    [Theory]
    [InlineData("Skip", 0, true, null)]
    [InlineData("Warn", 1, true, RuleSeverity.Warning)]
    [InlineData("Fail", 1, false, RuleSeverity.Error)]
    public async Task Malformed_Csv_Exceeding_MaxRecordLength_Should_Throw_IOException_And_Route_Through_HandleUnavailable(
        string onUnavailable,
        int expectedIssueCount,
        bool expectedIsSuccessful,
        RuleSeverity? expectedSeverity)
    {
        // Arrange
        using var scope = new TempDirectoryScope();
        var csvPath = Path.Combine(scope.Path, "oversized.csv");

        var sb = new StringBuilder(CsvMaxRecordLength + 8192);
        sb.AppendLine("urn,site_id");
        sb.Append("012345,\"unclosed_quote_start");
        var chunk = new string('x', 8_192);
        while (sb.Length <= CsvMaxRecordLength + 4_096)
        {
            sb.AppendLine();
            sb.Append(chunk);
        }

        await File.WriteAllTextAsync(csvPath, sb.ToString());

        var provider = CreateLocalStaticProvider(scope.Path);

        // Act & Assert 1 — Direct dataset read throws IOException
        await using (var directResponse = (await provider.QueryViewAsync(new CdeViewQueryRequest("oversized"))).ShouldSucceed())
        {
            directResponse.Status.Should().Be(CdeViewResponseStatus.Found);
            var act = async () => await ReadAllRowsAsync(directResponse.Dataset!);
            await act.Should().ThrowAsync<IOException>()
                .WithMessage("*maximum allowed length*");
        }

        // Act & Assert 2 — Workflow step catches IOException and routes cleanly via HandleUnavailable
        var schema = BuildSchemaWithCdeView("oversized_sites", "oversized", onUnavailable);
        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(),
            cdeViewProvider: provider);

        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":"012345","siteCode":"SITE-A"}""",
            pipelineName: PipelineNames.SubmissionFinalise);

        var report = (await runner.RunAsync(context)).ShouldSucceed();
        report.IsSuccessful().Should().Be(expectedIsSuccessful);

        var cdeIssues = (report.AllIssues ?? [])
            .Where(i => i.RuleId == "CdeView.Unavailable.oversized_sites")
            .ToList();
        cdeIssues.Should().HaveCount(expectedIssueCount);
        if (expectedSeverity.HasValue)
        {
            cdeIssues.Single().Severity.Should().Be(expectedSeverity.Value);
        }
    }

    [Theory]
    [InlineData("bad_array.json", "bad_array", "[{\"urn\":\"012345\"}, {malformed", "Skip", 0, true, null)]
    [InlineData("bad_array.json", "bad_array", "[{\"urn\":\"012345\"}, {malformed", "Warn", 1, true, RuleSeverity.Warning)]
    [InlineData("bad_array.json", "bad_array", "[{\"urn\":\"012345\"}, {malformed", "Fail", 1, false, RuleSeverity.Error)]
    [InlineData("bad_lines.ndjson", "bad_lines", "{\"urn\":\"012345\"}\n{not-valid-ndjson\n", "Skip", 0, true, null)]
    [InlineData("bad_lines.ndjson", "bad_lines", "{\"urn\":\"012345\"}\n{not-valid-ndjson\n", "Warn", 1, true, RuleSeverity.Warning)]
    [InlineData("bad_lines.ndjson", "bad_lines", "{\"urn\":\"012345\"}\n{not-valid-ndjson\n", "Fail", 1, false, RuleSeverity.Error)]
    public async Task Malformed_Json_And_Ndjson_Should_Throw_JsonException_And_Route_Through_HandleUnavailable(
        string fileName,
        string viewAddress,
        string malformedContent,
        string onUnavailable,
        int expectedIssueCount,
        bool expectedIsSuccessful,
        RuleSeverity? expectedSeverity)
    {
        // Arrange
        using var scope = new TempDirectoryScope();
        await File.WriteAllTextAsync(Path.Combine(scope.Path, fileName), malformedContent);

        var provider = CreateLocalStaticProvider(scope.Path);

        // Act & Assert 1 — Direct dataset read throws JsonException
        await using (var directResponse = (await provider.QueryViewAsync(new CdeViewQueryRequest(viewAddress))).ShouldSucceed())
        {
            directResponse.Status.Should().Be(CdeViewResponseStatus.Found);
            var act = async () => await ReadAllRowsAsync(directResponse.Dataset!);
            await act.Should().ThrowAsync<JsonException>();
        }

        // Act & Assert 2 — Workflow step catches JsonException and honours Skip/Warn/Fail
        var schema = BuildSchemaWithCdeView("bad_json_view", viewAddress, onUnavailable);
        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(),
            cdeViewProvider: provider);

        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":"012345","siteCode":"SITE-A"}""",
            pipelineName: PipelineNames.SubmissionFinalise);

        var report = (await runner.RunAsync(context)).ShouldSucceed();
        report.IsSuccessful().Should().Be(expectedIsSuccessful);

        var cdeIssues = (report.AllIssues ?? [])
            .Where(i => i.RuleId == "CdeView.Unavailable.bad_json_view")
            .ToList();
        cdeIssues.Should().HaveCount(expectedIssueCount);
        if (expectedSeverity.HasValue)
        {
            cdeIssues.Single().Severity.Should().Be(expectedSeverity.Value);
        }
    }

    [Theory]
    [InlineData("Skip", 0, true, SubmissionProcessOutcome.Succeeded)]
    [InlineData("Warn", 1, true, SubmissionProcessOutcome.Succeeded)]
    [InlineData("Fail", 1, false, SubmissionProcessOutcome.ValidationErrorsFound)]
    public async Task Missing_Static_View_Should_Honour_OnUnavailable_Policies_And_Warn_Should_Emit_Succeeded_Enrichment_Trace_In_SchemaVerification(
        string onUnavailable,
        int expectedIssueCount,
        bool expectedIsSuccessful,
        SubmissionProcessOutcome expectedEnrichmentTraceOutcome)
    {
        // Arrange
        using var scope = new TempDirectoryScope();
        var provider = CreateLocalStaticProvider(scope.Path);

        var viewsSetting = JsonNode.Parse($$"""
        [
          {
            "alias": "missing_sites",
            "viewAddress": "cde.gold.does_not_exist",
            "onUnavailable": "{{onUnavailable}}"
          }
        ]
        """)!;

        var validationPolicy = new SchemaValidationPolicy
        {
            Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
            {
                [WorkflowStepIds.CdeViewEnrichment] = new(
                    enabled: true,
                    settings: new Dictionary<string, JsonNode?> { [CdeViewEnrichmentWorkflowStep.ViewsSettingKey] = viewsSetting })
            }
        };

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .ConfigureMetadata(m => m
                .WithIdentifierConfig(new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true })
                .WithValidationPolicy(validationPolicy))
            .Build();

        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(),
            cdeViewProvider: provider);

        // Act 1 — Direct WorkflowRunner execution
        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":"012345","siteCode":"SITE-A"}""",
            pipelineName: PipelineNames.SubmissionFinalise);

        var report = (await runner.RunAsync(context)).ShouldSucceed();

        // Assert 1
        report.IsSuccessful().Should().Be(expectedIsSuccessful);
        (report.AllIssues ?? [])
            .Where(i => i.RuleId == "CdeView.Unavailable.missing_sites")
            .Should().HaveCount(expectedIssueCount);

        var workflowCdeTrace = report.EngineTraces!.Single(t => t.Descriptor.EngineId == WorkflowStepIds.CdeViewEnrichment);
        workflowCdeTrace.Outcome.Key.Should().Be(expectedEnrichmentTraceOutcome);

        // Act 2 — Verify via SchemaVerificationService (specifically checking Warn emits Succeeded, NOT ValidationErrorsFound)
        var verifier = TestValidationFactory.CreateSchemaVerificationService(
            pipelineDispatcher: TestValidationFactory.CreatePipelineDispatcher(runner));

        var verification = (await verifier.VerifyCandidateSchemaAsync(
            rawSchemaJson: SimpleSchemaJson,
            rawRulesJson: null,
            sampleValidPayloads: ["""{"urn":"012345","siteCode":"SITE-A"}"""],
            sampleInvalidPayloads: [],
            identifierConfig: new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true },
            validationPolicy: validationPolicy)).ShouldSucceed();

        // Assert 2
        verification.IsSuccessful.Should().Be(expectedIsSuccessful);
        var verificationCdeTrace = verification.EngineTraces!
            .Single(t => t.Descriptor.EngineId == WorkflowStepIds.CdeViewEnrichment);
        verificationCdeTrace.Outcome.Key.Should().Be(expectedEnrichmentTraceOutcome);

        if (onUnavailable == "Warn")
        {
            verification.Warnings.Should().Contain(w => w.RuleId == "CdeView.Unavailable.missing_sites");
            verificationCdeTrace.Outcome.Key.Should().Be(SubmissionProcessOutcome.Succeeded);
            verificationCdeTrace.Outcome.Key.Should().NotBe(SubmissionProcessOutcome.ValidationErrorsFound);
        }
    }

    [Fact]
    public async Task JsonCdeDataset_Columns_Should_Populate_Inferred_Columns_And_Fallback_To_Trimmed_Source_On_Null_Or_Whitespace_Mapping()
    {
        // Arrange
        using var scope = new TempDirectoryScope();
        await File.WriteAllTextAsync(
            Path.Combine(scope.Path, "sites_array.json"),
            """[{"urn":"012345","site_id":"SITE-1","floors":2}]""");
        await File.WriteAllTextAsync(
            Path.Combine(scope.Path, "sites_lines.ndjson"),
            "{\"urn\":\"012345\",\"block_code\":\"BLK-1\"}\n");

        var provider = CreateLocalStaticProvider(scope.Path);

        var viewsSetting = JsonNode.Parse("""
        [
          {
            "alias": "json_unmapped",
            "viewAddress": "sites_array"
          },
          {
            "alias": "ndjson_unmapped",
            "viewAddress": "sites_lines"
          },
          {
            "alias": "json_whitespace_mapping",
            "viewAddress": "sites_array",
            "mapping": {
              " urn ": "  ",
              "site_id": "code"
            }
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
            TestValidationFactory.CreateQualityRuleCoordinator(),
            cdeViewProvider: provider);

        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":"012345","siteCode":"SITE-1"}""",
            pipelineName: PipelineNames.SubmissionFinalise);

        // Act 1 — Workflow enrichment populates inferred columns and handles whitespace mapping target
        var report = (await runner.RunAsync(context)).ShouldSucceed();

        // Assert 1
        report.IsSuccessful().Should().BeTrue();
        context.TryGetItem<CdeViewResultsContextItem>(out var cdeResults).Should().BeTrue();

        var jsonUnmapped = cdeResults!.Views["json_unmapped"];
        jsonUnmapped.Columns.Select(c => c.Name).Should().BeEquivalentTo(["urn", "site_id", "floors"]);

        var ndjsonUnmapped = cdeResults.Views["ndjson_unmapped"];
        ndjsonUnmapped.Columns.Select(c => c.Name).Should().BeEquivalentTo(["urn", "block_code"]);

        var whitespaceMapped = cdeResults.Views["json_whitespace_mapping"];
        whitespaceMapped.Columns.Select(c => c.Name).Should().ContainInOrder("urn", "code");
        whitespaceMapped.Rows.Should().ContainSingle();
        whitespaceMapped.Rows[0]["urn"].Should().Be("012345");
        whitespaceMapped.Rows[0]["code"].Should().Be("SITE-1");

        // Act 2 — Direct provider query with null and whitespace mapping targets
        var mappingWithNullAndWhitespace = new Dictionary<string, string>
        {
            [" urn "] = null!,
            ["site_id"] = "   "
        };

        await using var directResponse = (await provider.QueryViewAsync(
            new CdeViewQueryRequest("sites_array", ColumnMapping: mappingWithNullAndWhitespace))).ShouldSucceed();

        // Assert 2
        directResponse.Dataset.Should().NotBeNull();
        directResponse.Dataset!.Columns.Select(c => c.Name).Should().ContainInOrder("urn", "site_id");
        var directRows = await ReadAllRowsAsync(directResponse.Dataset);
        directRows.Should().ContainSingle();
        directRows[0]["urn"].Should().Be("012345");
        directRows[0]["site_id"].Should().Be("SITE-1");
    }

    [Fact]
    public void CdeViewOptions_DataAnnotations_Should_Reject_OutOfRange_Limits_And_Invalid_Provider_Enum()
    {
        // Arrange — Valid defaults pass
        var validOptions = new CdeViewOptions();
        ValidateDataAnnotations(validOptions, out var validResults).Should().BeTrue();
        validResults.Should().BeEmpty();

        // Act & Assert — Out-of-range MaxMaterializedRows (below 1 and above 1_000_000)
        var zeroMaxRows = new CdeViewOptions { MaxMaterializedRows = 0 };
        ValidateDataAnnotations(zeroMaxRows, out var zeroMaxRowsResults).Should().BeFalse();
        zeroMaxRowsResults.Should().Contain(r => r.MemberNames.Contains(nameof(CdeViewOptions.MaxMaterializedRows)));

        var excessiveMaxRows = new CdeViewOptions { MaxMaterializedRows = 1_000_001 };
        ValidateDataAnnotations(excessiveMaxRows, out var excessiveMaxRowsResults).Should().BeFalse();
        excessiveMaxRowsResults.Should().Contain(r => r.MemberNames.Contains(nameof(CdeViewOptions.MaxMaterializedRows)));

        // Act & Assert — Negative DefaultCacheSeconds
        var negativeCache = new CdeViewOptions { DefaultCacheSeconds = -1 };
        ValidateDataAnnotations(negativeCache, out var negativeCacheResults).Should().BeFalse();
        negativeCacheResults.Should().Contain(r => r.MemberNames.Contains(nameof(CdeViewOptions.DefaultCacheSeconds)));

        // Act & Assert — Invalid enum Provider
        var invalidProvider = new CdeViewOptions { Provider = (CdeViewProviderKind)999 };
        ValidateDataAnnotations(invalidProvider, out var invalidProviderResults).Should().BeFalse();
        invalidProviderResults.Should().Contain(r => r.MemberNames.Contains(nameof(CdeViewOptions.Provider)));
    }

    [Fact]
    public async Task BlobStaticCdeViewProvider_MemoryCache_Should_Evict_Stale_Entry_On_Delete_And_Bypass_When_CacheSeconds_Is_Zero()
    {
        // Arrange
        using var scope = new TempDirectoryScope();
        var csvPath = Path.Combine(scope.Path, "cached_sites.csv");
        await File.WriteAllTextAsync(csvPath, "urn,site_id\n012345,SITE-1\n");

        using var trackingCache = new TrackingMemoryCache();
        var sut = CreateLocalStaticProvider(scope.Path, cache: trackingCache, defaultCacheSeconds: 300);

        // Act 1 — First query with CacheSeconds > 0 populates cache
        await using (var first = (await sut.QueryViewAsync(
            new CdeViewQueryRequest("cached_sites", CacheSeconds: 120))).ShouldSucceed())
        {
            first.Status.Should().Be(CdeViewResponseStatus.Found);
            (await ReadAllRowsAsync(first.Dataset!)).Should().ContainSingle();
        }

        trackingCache.SetCount.Should().Be(1);
        trackingCache.EntryCount.Should().Be(1);

        // Act 2 — Second query hits cache without re-inserting
        await using (var second = (await sut.QueryViewAsync(
            new CdeViewQueryRequest("cached_sites", CacheSeconds: 120))).ShouldSucceed())
        {
            second.Status.Should().Be(CdeViewResponseStatus.Found);
            (await ReadAllRowsAsync(second.Dataset!)).Should().ContainSingle();
        }

        trackingCache.HitCount.Should().BeGreaterThanOrEqualTo(1);
        trackingCache.SetCount.Should().Be(1);

        // Act 3 — Delete underlying local file before TTL expires -> stale cache entry evicted and Unavailable returned
        File.Delete(csvPath);

        await using (var afterDelete = (await sut.QueryViewAsync(
            new CdeViewQueryRequest("cached_sites", CacheSeconds: 120))).ShouldSucceed())
        {
            afterDelete.Status.Should().Be(CdeViewResponseStatus.Unavailable);
            afterDelete.Dataset.Should().BeNull();
        }

        trackingCache.RemoveCount.Should().BeGreaterThanOrEqualTo(1);
        trackingCache.EntryCount.Should().Be(0);

        // Act 4 — CacheSeconds == 0 bypasses cache completely
        var noCachePath = Path.Combine(scope.Path, "uncached_sites.csv");
        await File.WriteAllTextAsync(noCachePath, "urn,site_id\n012345,SITE-2\n");

        using var bypassCache = new TrackingMemoryCache();
        var bypassSut = CreateLocalStaticProvider(scope.Path, cache: bypassCache, defaultCacheSeconds: 300);

        await using (var uncached1 = (await bypassSut.QueryViewAsync(
            new CdeViewQueryRequest("uncached_sites", CacheSeconds: 0))).ShouldSucceed())
        {
            uncached1.Status.Should().Be(CdeViewResponseStatus.Found);
            (await ReadAllRowsAsync(uncached1.Dataset!)).Should().ContainSingle();
        }

        await using (var uncached2 = (await bypassSut.QueryViewAsync(
            new CdeViewQueryRequest("uncached_sites", CacheSeconds: 0))).ShouldSucceed())
        {
            uncached2.Status.Should().Be(CdeViewResponseStatus.Found);
            (await ReadAllRowsAsync(uncached2.Dataset!)).Should().ContainSingle();
        }

        bypassCache.TryGetCount.Should().Be(0);
        bypassCache.SetCount.Should().Be(0);
        bypassCache.EntryCount.Should().Be(0);
    }

    [Fact]
    public async Task ReferenceDataEnrichmentWorkflowStep_On_SchemaVerify_With_AmbientReferenceFixtures_Should_FallBack_To_Fixtures_When_Provider_Fails()
    {
        // Arrange
        var refProvider = Substitute.For<IReferenceDataProvider>();
        refProvider.GetReferenceDatasetsAsync(Arg.Any<SchemaMetadata>(), Arg.Any<CancellationToken>())
            .Returns(Result<IReadOnlyDictionary<string, JsonNode?>>.Failure(
                Error.Failure(ErrorCodes.StorageReadFailed, new { Reason = "Live storage unavailable offline" })));

        var rules = new QualityRulesBuilder()
            .AddCelRule(
                "REF-SITE-CODE-VALID",
                "/",
                "siteCode must exist in reference fixture",
                "this.siteCode in ambient.reference.allowed_sites")
            .BuildList();

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .ConfigureMetadata(m => m
                .WithIdentifierConfig(new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true })
                .WithValidationPolicy(new SchemaValidationPolicy
                {
                    Steps = new Dictionary<string, WorkflowStepPolicy>
                    {
                        [WorkflowStepIds.ReferenceDataEnrichment] = new(enabled: true)
                    }
                }))
            .WithRules(rules)
            .Build();

        var runner = TestValidationFactory.CreateWorkflowRunner(
            TestValidationFactory.CreateJsonSchemaValidator(),
            TestValidationFactory.CreateQualityRuleCoordinator(),
            referenceDataProvider: refProvider);

        var ambientFixtures = new Dictionary<string, JsonNode?>
        {
            ["reference"] = JsonNode.Parse("""{ "allowed_sites": ["SITE-A", "SITE-B"] }""")
        };

        var context = new WorkflowContext(
            WorkflowOperationKind.SchemaVerify,
            schema,
            """{"urn":"012345","siteCode":"SITE-A"}""",
            ambientFixtures: ambientFixtures,
            pipelineName: PipelineNames.SchemaVerify);

        // Act
        var report = (await runner.RunAsync(context)).ShouldSucceed();

        // Assert
        report.IsSuccessful().Should().BeTrue();
        context.StepOutcomes[WorkflowStepIds.ReferenceDataEnrichment].WasSkipped.Should().BeFalse();
        context.StepOutcomes[WorkflowStepIds.ReferenceDataEnrichment].Succeeded.Should().BeTrue();
        context.AmbientContext.Should().ContainKey("reference");
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""{"sites":[123,null],"blocks":["bad"],"evidence":[true]}""")]
    [InlineData("""{"sites":[{"id":"S-1","blocks":["bad",null,42]},123,null],"blocks":["bad"],"evidence":[true,null]}""")]
    public async Task PayloadEntityEnrichmentWorkflowStep_With_NonObject_Root_Or_Items_Should_Execute_Without_Throwing(
        string payloadJson)
    {
        // Arrange — permissive schema so structural validation passes and PayloadEntityEnrichment executes
        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson("""{"$schema":"https://json-schema.org/draft/2020-12/schema"}""")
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
            TestValidationFactory.CreateQualityRuleCoordinator());

        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            payloadJson,
            pipelineName: PipelineNames.SubmissionFinalise);

        // Act
        var report = (await runner.RunAsync(context)).ShouldSucceed();

        // Assert
        report.IsSuccessful().Should().BeTrue();
        context.TryGetItem<PayloadEntitiesContextItem>(out var extracted).Should().BeTrue();
        extracted.Should().NotBeNull();
        extracted!.ValidBlockIds.Should().BeEmpty();
        extracted.ValidEvidenceIds.Should().BeEmpty();
    }

    [Fact]
    public void WorkflowContext_NonGeneric_SetItem_Should_Be_Retrievable_By_ConcreteType_And_Interface()
    {
        // Arrange
        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(SimpleSchemaJson)
            .Build();
        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            """{"urn":"012345","siteCode":"SITE-A"}""");

        var concrete = new CustomConcreteContextItem("marker-value");
        IWorkflowContextItem asInterface = concrete;

        // Act — intentionally invoke the non-generic SetItem(IWorkflowContextItem) overload
        context.SetItem(asInterface);

        // Assert — retrievable via ConcreteType, custom sub-interface, AND base IWorkflowContextItem
        context.TryGetItem<CustomConcreteContextItem>(out var retrievedConcrete).Should().BeTrue();
        retrievedConcrete.Should().BeSameAs(concrete);

        context.TryGetItem<ICustomMarkerContextItem>(out var retrievedCustomInterface).Should().BeTrue();
        retrievedCustomInterface.Should().BeSameAs(concrete);

        context.TryGetItem<IWorkflowContextItem>(out var retrievedBaseInterface).Should().BeTrue();
        retrievedBaseInterface.Should().NotBeNull();
    }

    private static BlobStaticCdeViewProvider CreateLocalStaticProvider(
        string localPath,
        IMemoryCache? cache = null,
        int defaultCacheSeconds = 300)
    {
        return new BlobStaticCdeViewProvider(
            Substitute.For<BlobServiceClient>(),
            Options.Create(new CdeViewOptions
            {
                Provider = CdeViewProviderKind.BlobStatic,
                ContainerName = string.Empty,
                LocalPath = localPath,
                DefaultCacheSeconds = defaultCacheSeconds
            }),
            cache ?? new MemoryCache(new MemoryCacheOptions()));
    }

    private static ResolvedSchema BuildSchemaWithCdeView(
        string alias,
        string viewAddress,
        string onUnavailable)
    {
        var viewsSetting = JsonNode.Parse($$"""
        [
          {
            "alias": "{{alias}}",
            "viewAddress": "{{viewAddress}}",
            "onUnavailable": "{{onUnavailable}}"
          }
        ]
        """)!;

        return new ResolvedSchemaBuilder()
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
    }

    private static async Task<List<IReadOnlyDictionary<string, object?>>> ReadAllRowsAsync(ICdeDataset dataset)
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        await foreach (var row in dataset.ReadRowsAsync())
        {
            rows.Add(row);
        }

        return rows;
    }

    private static bool ValidateDataAnnotations(object instance, out List<ValidationResult> results)
    {
        results = [];
        return Validator.TryValidateObject(instance, new ValidationContext(instance), results, validateAllProperties: true);
    }

    private interface ICustomMarkerContextItem : IWorkflowContextItem
    {
        string Tag { get; }
    }

    private sealed record CustomConcreteContextItem(string Tag) : ICustomMarkerContextItem;

    private sealed class TrackingMemoryCache : IMemoryCache
    {
        private readonly MemoryCache _inner = new(new MemoryCacheOptions());

        public int TryGetCount { get; private set; }
        public int HitCount { get; private set; }
        public int SetCount { get; private set; }
        public int RemoveCount { get; private set; }
        public int EntryCount => _inner.Count;

        public ICacheEntry CreateEntry(object key)
        {
            SetCount++;
            return _inner.CreateEntry(key);
        }

        public void Remove(object key)
        {
            RemoveCount++;
            _inner.Remove(key);
        }

        public bool TryGetValue(object key, out object? value)
        {
            TryGetCount++;
            var found = _inner.TryGetValue(key, out value);
            if (found)
            {
                HitCount++;
            }

            return found;
        }

        public void Dispose() => _inner.Dispose();
    }
}
