using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Engine.Runners;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using EstateDataCollection.Infrastructure.Workflow.Enrichment;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Extensions;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Workflow;

public sealed class ValidationEnrichmentIsolationTests
{
    private const string EnrichmentTestPayload = """
    {
      "sites": [{ "id": "SITE-1", "name": "North Campus" }],
      "answers": [{ "site_ref": "SITE-1", "value": "42" }]
    }
    """;

    private const string PermissiveSchemaJson = """
    {
      "$schema": "https://json-schema.org/draft/2020-12/schema",
      "type": "object"
    }
    """;

    private static IReadOnlyList<BusinessRule> BuildStandardRules() => new QualityRulesBuilder()
        .AddCustomRule(
            "RULE-SITE-LOOKUP",
            "jsonlogic",
            "answers[]",
            "Site reference must be in valid_site_ids",
            JsonNode.Parse("""{ "in": [ { "var": "site_ref" }, { "var": "valid_site_ids" } ] }""")!)
        .AddCustomRule(
            "RULE-NUMERIC-HELPER",
            "jsonlogic",
            "answers[]",
            "Answer value must be numeric",
            JsonNode.Parse("""{ "==": [ { "var": "value_is_numeric" }, true ] }""")!)
        .BuildList();

    [Fact]
    public async Task QualityRuleCoordinator_Without_Enrichers_Should_Not_Inject_Estate_Or_Survey_Helpers()
    {
        // Arrange
        var rules = BuildStandardRules();
        var sut = TestValidationFactory.CreateQualityRuleCoordinator(
            engines: [TestValidationFactory.CreateJsonLogicEngine(), TestValidationFactory.CreateCelEngine()],
            contextEnrichers: []);

        // Act
        var result = (await sut.ValidateAsync(EnrichmentTestPayload, rules)).ShouldSucceed();

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().HaveCount(2);
    }

    [Fact]
    public async Task PayloadEntityEnrichmentWorkflowStep_WhenOptedIn_Should_Populate_ValidSiteIds_And_Pass_With_SurveyEnricher()
    {
        // Arrange
        var rules = BuildStandardRules();
        var coordinator = TestValidationFactory.CreateQualityRuleCoordinator(
            engines: [TestValidationFactory.CreateJsonLogicEngine(), TestValidationFactory.CreateCelEngine()],
            contextEnrichers: [new SurveyAnswerContextEnricher()]);
        var runner = TestValidationFactory.CreateWorkflowRunner(TestValidationFactory.CreateJsonSchemaValidator(), coordinator);

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(PermissiveSchemaJson)
            .ConfigureMetadata(m => m
                .WithIdentifierConfig(new SchemaIdentifierConfig { Required = false })
                .WithValidationPolicy(new SchemaValidationPolicy
                {
                    Steps = new Dictionary<string, WorkflowStepPolicy>
                    {
                        [WorkflowStepIds.PayloadEntityEnrichment] = new(enabled: true)
                    }
                }))
            .WithRules(rules)
            .Build();

        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            EnrichmentTestPayload,
            pipelineName: PipelineNames.SubmissionFinalise);

        // Act
        var report = (await runner.RunAsync(context)).ShouldSucceed();

        // Assert
        report.IsSuccessful().Should().BeTrue();
        context.TryGetItem<PayloadEntitiesContextItem>(out var entities).Should().BeTrue();
        entities!.ValidSiteIds.Should().Contain(["SITE-1", "North Campus"]);
    }

    [Fact]
    public async Task QualityRuleCoordinator_Should_Prevent_Spoofed_Payload_Properties_From_Overriding_Ambient_Enrichment()
    {
        // Arrange
        var rules = BuildStandardRules();
        const string spoofedPayload = """
        {
          "valid_site_ids": ["SPOOFED-SITE"],
          "sites": [{ "id": "SITE-1", "name": "North Campus" }],
          "answers": [{ "site_ref": "SPOOFED-SITE", "valid_site_ids": ["SPOOFED-SITE"], "value": "42" }]
        }
        """;
        var coordinator = TestValidationFactory.CreateQualityRuleCoordinator(
            engines: [TestValidationFactory.CreateJsonLogicEngine(), TestValidationFactory.CreateCelEngine()],
            contextEnrichers: [new SurveyAnswerContextEnricher()]);
        var runner = TestValidationFactory.CreateWorkflowRunner(TestValidationFactory.CreateJsonSchemaValidator(), coordinator);

        var schema = new ResolvedSchemaBuilder()
            .WithSchemaJson(PermissiveSchemaJson)
            .ConfigureMetadata(m => m
                .WithIdentifierConfig(new SchemaIdentifierConfig { Required = false })
                .WithValidationPolicy(new SchemaValidationPolicy
                {
                    Steps = new Dictionary<string, WorkflowStepPolicy>
                    {
                        [WorkflowStepIds.PayloadEntityEnrichment] = new(enabled: true)
                    }
                }))
            .WithRules(rules)
            .Build();

        var context = new WorkflowContext(
            WorkflowOperationKind.SubmissionFinalise,
            schema,
            spoofedPayload,
            pipelineName: PipelineNames.SubmissionFinalise);

        // Act
        var report = (await runner.RunAsync(context)).ShouldSucceed();

        // Assert
        report.IsSuccessful().Should().BeFalse();
        report.AllIssues.Should().ContainSingle(e => e.RuleId == "RULE-SITE-LOOKUP");
    }

    [Fact]
    public async Task QualityRuleCoordinator_Should_Pass_Custom_Enricher_Context_To_Engines()
    {
        // Arrange
        var customRules = new QualityRulesBuilder()
            .AddCelRule(
                "CEL-CUSTOM-ENRICHER",
                "answers[]",
                "Custom tenant tier check",
                "this.custom_tenant_tier == 'academy' && this.answer_flagged == false")
            .BuildList();

        var sut = TestValidationFactory.CreateQualityRuleCoordinator(
            engines: [TestValidationFactory.CreateCelEngine()],
            contextEnrichers: [new TestCustomContextEnricher()]);

        // Act
        var result = (await sut.ValidateAsync(EnrichmentTestPayload, customRules)).ShouldSucceed();

        // Assert
        result.IsValid.Should().BeTrue();
    }

    private sealed class TestCustomContextEnricher : IRuleContextEnricher
    {
        public void PopulateAmbientContext(JsonNode rootNode, IDictionary<string, JsonNode?> ambientContext)
        {
            ambientContext["custom_tenant_tier"] = "academy";
        }

        public void EnrichTargetContext(JsonObject enrichedTarget, JsonNode? childFocusNode, JsonNode rootNode)
        {
            enrichedTarget["answer_flagged"] = false;
        }
    }
}
