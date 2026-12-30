using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Admin.UI.Assets;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Functions.BuiltIn;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.AzureFunctions.Admin.Routes.Admin;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Dialects.EdcSurveyV1;
using EstateDataCollection.Dialects.EdcSurveyV1.Functions;
using EstateDataCollection.Dialects.EdcSurveyV1.Models;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Infrastructure.Registry;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using EstateDataCollection.Infrastructure.Workflow.Enrichment;
using EstateDataCollection.Tests.Common.Builders.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using msOptions = Microsoft.Extensions.Options.Options;

namespace EstateDataCollection.Tests.Unit.Performance;

public sealed class Phase2PerformanceOptimizationTests
{
    [Fact]
    public void NumericToleranceScope_Should_Preserve_Nesting_And_NoOp_When_Equal()
    {
        NumericToleranceScope.Current.Should().BeNull();
        using (NumericToleranceScope.Push(0.01))
        {
            NumericToleranceScope.Current.Should().Be(0.01);
            using (NumericToleranceScope.Push(0.01))
            {
                NumericToleranceScope.Current.Should().Be(0.01);
            }

            NumericToleranceScope.Current.Should().Be(0.01);
            using (NumericToleranceScope.Push(0.05))
            {
                NumericToleranceScope.Current.Should().Be(0.05);
            }

            NumericToleranceScope.Current.Should().Be(0.01);
        }

        NumericToleranceScope.Current.Should().BeNull();
    }

    [Fact]
    public async Task CelQualityEngine_ZeroCloneBindings_Should_Support_Parent_Ancestors_Root_Index_Ambient_And_Enrichers()
    {
        var opts = msOptions.Create(new ValidationOptions { DefaultEngine = "cel" });
        var celEngine = new CelQualityEngine(opts);
        var coordinator = new QualityRuleCoordinator(
            [celEngine],
            [new SurveyAnswerContextEnricher()],
            opts,
            new QualityRuleCoordinatorInstrumentation(NullLogger<QualityRuleCoordinator>.Instance));

        const string payload = """
            {
              "school": { "urn": "104521" },
              "sites": [
                {
                  "siteId": "S1",
                  "blocks": [
                    { "blockId": "B1", "area": 100 },
                    { "blockId": "B2", "area": 250 }
                  ]
                }
              ],
              "answers": [
                { "value": "42.5", "asset_type": "BLOCK" }
              ]
            }
            """;

        var rules = new List<BusinessRule>
        {
            new()
            {
                Id = "cel-parent-root-index",
                Path = "sites[].blocks[]",
                Engine = "cel",
                Severity = RuleSeverity.Error,
                Implementation = JsonValue.Create(
                    "$parent.siteId == 'S1' && $root.school.urn == '104521' && $index >= 0 && school.urn == '104521' && ambientFlag == true")
            },
            new()
            {
                Id = "cel-enricher-props",
                Path = "answers[]",
                Engine = "cel",
                Severity = RuleSeverity.Error,
                Implementation = JsonValue.Create("value_is_numeric == true && question.expected_asset_type == 'BLOCK'")
            }
        };

        var ambient = new Dictionary<string, JsonNode?> { ["ambientFlag"] = JsonValue.Create(true) };
        var result = await coordinator.ValidateAsync(
            payload,
            rules,
            new BusinessRuleValidationOptions(AdditionalAmbientContext: ambient));

        result.IsSuccess.Should().BeTrue();
        result.Value.Errors.Should().BeEmpty();
    }

    [Fact]
    public void JsonLogicQualityEngine_Should_Evaluate_Both_FastPath_And_ContextBound_Rules()
    {
        var engine = new JsonLogicQualityEngine(msOptions.Create(new ValidationOptions()));
        var ctx = JsonNode.Parse("""{"status":"ACTIVE","items":[1,2,3],"start":"2025-01-01","end":"2025-06-01"}""")!;

        // Fast-path rule (no .length or relational operators)
        var fastRule = new BusinessRule
        {
            Id = "jl-fast",
            Engine = "jsonlogic",
            Implementation = JsonNode.Parse("""{"==":[{"var":"status"},"ACTIVE"]}""")
        };
        engine.Evaluate(fastRule, ctx, ctx).Value.Should().BeTrue();
        engine.Evaluate(fastRule, ctx, ctx).Value.Should().BeTrue();

        // Context-bound rule (.length + ISO date comparison)
        var boundRule = new BusinessRule
        {
            Id = "jl-bound",
            Engine = "jsonlogic",
            Implementation = JsonNode.Parse("""{"and":[{">":[{"var":"items.length"},2]},{"<":[{"var":"start"},{"var":"end"}]}]}""")
        };
        engine.Evaluate(boundRule, ctx, ctx).Value.Should().BeTrue();
    }

    [Fact]
    public void EdcSubmissionIndex_Should_Cache_ContractLookup_Memoize_UniqueAcross_And_Index_EvidenceLinks()
    {
        var yaml = EdcSurveyV1ContractBuilder.BuildNonCcdOdcsYaml();
        var parser = new OdcsContractParser(new ContractDialectRegistry([new EdcSurveyEnvelopeV1Dialect()]));
        var parsed = parser.Parse(yaml);
        parsed.IsSuccess.Should().BeTrue();
        var contract = parsed.Value.DialectAttachments.GetEdcContract()!;

        var payload = JsonNode.Parse("""
            {
              "entities": [
                { "entityId": "E1", "levelCode": "SITE", "businessKey": "S1" },
                { "entityId": "E2", "levelCode": "SITE", "businessKey": "S2" }
              ],
              "answerSets": [
                {
                  "answerSetId": "AS1",
                  "entityId": "E1",
                  "answers": [
                    { "answerId": "A1", "questionId": "Q-1", "placementId": "P-1", "valueText": "VAL-1" }
                  ]
                },
                {
                  "answerSetId": "AS2",
                  "entityId": "E2",
                  "answers": [
                    { "answerId": "A2", "questionId": "Q-1", "placementId": "P-1", "valueText": "VAL-2" }
                  ]
                }
              ],
              "evidence": [
                { "evidenceId": "EV1", "evidenceTag": "PHOTO", "links": [{ "targetType": "answer", "targetId": "A1" }] },
                { "evidenceId": "EV2", "evidenceTag": "PHOTO", "links": [{ "targetType": "entity", "targetId": "E1", "questionId": "Q-1" }] },
                { "evidenceId": "EV3", "evidenceTag": "OTHER", "links": [{ "targetType": "entity", "targetId": "E1" }] }
              ]
            }
            """)!;

        var idx1 = new EdcSubmissionIndex(payload, contract, isLiveSubmission: false);
        var idx2 = new EdcSubmissionIndex(payload, contract, isLiveSubmission: false);

        // Static contract lookup dictionaries are shared by reference across submissions for the same contract
        ReferenceEquals(idx1.LevelsByCode, idx2.LevelsByCode).Should().BeTrue();
        ReferenceEquals(idx1.ActiveCodesByListId, idx2.ActiveCodesByListId).Should().BeTrue();

        var fnCtx = new RuleFunctionExecutionContext { RootPayload = payload, CurrentEntityId = "E1" };
        fnCtx.State[EdcSubmissionIndex.StateKey] = idx1;

        var countFn = new CountEvidenceFunction();
        countFn.Invoke(["Q-1", "PHOTO"], fnCtx).Should().Be(2L);

        var uniqueFn = new UniqueAcrossFunction();
        uniqueFn.Invoke(["Q-1"], fnCtx).Should().Be(true);
        idx1.TryGetCachedUniqueAcross("Q-1", out var memoized).Should().BeTrue();
        memoized.Should().BeTrue();
    }

    [Fact]
    public void StringExtensions_WordCount_And_Matches_Should_Produce_Exact_Results()
    {
        "submissions/{submissionId}/v{version}".FormatWith(new { submissionId = "abc", version = 3 })
            .Should().Be("submissions/abc/v3");

        var wordCount = new WordCountFunction();
        wordCount.Invoke(["  one   two\tthree\nfour  "], null).Should().Be(4L);
        wordCount.Invoke(["   "], null).Should().Be(0L);

        var matches = new MatchesFunction();
        matches.Invoke(["ABC-123"], null).Should().Be(false);
        matches.Invoke(["ABC-123", "^[A-Z]{3}-\\d{3}$"], null).Should().Be(true);
        matches.Invoke(["abc-123", "^[A-Z]{3}-\\d{3}$"], null).Should().Be(false);
    }

    [Fact]
    public void GetStaticAssetEndpoint_Should_Serve_Precompressed_Brotli_And_Gzip_With_Vary_Header()
    {
        EmbeddedUiAssetProvider.TryReadAsset("css/dfe-branding.css", out var rawBytes, out _, out _).Should().BeTrue();

        var endpoint = new GetStaticAssetEndpoint();

        var brHttp = new DefaultHttpContext();
        brHttp.Request.Headers["Accept-Encoding"] = "gzip, deflate, br";
        var brResult = endpoint.Handle(brHttp.Request, "css/dfe-branding.css").Should().BeOfType<FileContentResult>().Subject;
        brHttp.Response.Headers["Content-Encoding"].ToString().Should().Be("br");
        brHttp.Response.Headers["Vary"].ToString().Should().Be("Accept-Encoding");
        brResult.FileContents.Length.Should().BeLessThan(rawBytes.Length);

        var gzHttp = new DefaultHttpContext();
        gzHttp.Request.Headers["Accept-Encoding"] = "gzip";
        var gzResult = endpoint.Handle(gzHttp.Request, "css/dfe-branding.css").Should().BeOfType<FileContentResult>().Subject;
        gzHttp.Response.Headers["Content-Encoding"].ToString().Should().Be("gzip");
        gzResult.FileContents.Length.Should().BeLessThan(rawBytes.Length);

        var plainHttp = new DefaultHttpContext();
        var plainResult = endpoint.Handle(plainHttp.Request, "css/dfe-branding.css").Should().BeOfType<FileContentResult>().Subject;
        plainHttp.Response.Headers.ContainsKey("Content-Encoding").Should().BeFalse();
        plainResult.FileContents.Length.Should().Be(rawBytes.Length);
    }
}
