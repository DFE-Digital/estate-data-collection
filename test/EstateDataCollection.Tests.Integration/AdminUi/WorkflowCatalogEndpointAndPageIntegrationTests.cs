using System.Net;
using AwesomeAssertions;
using EstateDataCollection.Application.UseCases.Schema.GetWorkflowCatalog;
using EstateDataCollection.Application.Validators.Workflow;
using EstateDataCollection.AzureFunctions.Admin.Routes.Admin;
using EstateDataCollection.AzureFunctions.Admin.Routes.Api;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Tests.Common.Fixtures;
using EstateDataCollection.Tests.Integration.Builders;
using EstateDataCollection.Tests.Integration.Extensions;
using EstateDataCollection.Tests.Integration.Fixtures;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace EstateDataCollection.Tests.Integration.AdminUi;

[Collection("AzuriteCollection")]
public sealed class WorkflowCatalogEndpointAndPageIntegrationTests(AzuriteFixture fixture)
    : IDisposable
{
    private readonly IntegrationEndpointHarness _harness = new(fixture);
    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task GetWorkflowCatalogEndpoint_Should_Expose_Registered_Engines_Steps_And_Default_Pipeline()
    {
        // Act
        var response = await _harness.Get<GetWorkflowCatalogEndpoint>()
            .HandleAsync(HttpRequestBuilder.Empty(), CancellationToken.None);

        // Assert
        var catalog = response.ShouldBeApiSuccess<GetWorkflowCatalogResult>(StatusCodes.Status200OK);

        catalog.Engines.Select(e => e.Descriptor.EngineId).Should().BeEquivalentTo(
        [
            "json-schema",
            "identifier-extractor",
            "payload-entity-enrichment",
            "cross-submission-enrichment",
            "reference-data-enrichment",
            "cde-view-enrichment",
            "jsonlogic",
            "cel",
            "unique",
            "contract-consistency-analyser"
        ]);

        catalog.Steps.Select(s => s.StepName).Should().BeEquivalentTo(
        [
            WorkflowStepIds.JsonSchema,
            WorkflowStepIds.IdentifierExtraction,
            WorkflowStepIds.PayloadEntityEnrichment,
            WorkflowStepIds.CrossSubmissionEnrichment,
            WorkflowStepIds.ReferenceDataEnrichment,
            WorkflowStepIds.CdeViewEnrichment,
            WorkflowStepIds.QualityRules
        ]);

        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.JsonSchema).Status.Key
            .Should().Be(WorkflowStepActivationStatus.EnabledByDefault);
        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.IdentifierExtraction).Status.Key
            .Should().Be(WorkflowStepActivationStatus.EnabledByDefault);
        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.QualityRules).Status.Key
            .Should().Be(WorkflowStepActivationStatus.EnabledByDefault);
        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.PayloadEntityEnrichment).Status.Key
            .Should().Be(WorkflowStepActivationStatus.DisabledByDefault);
        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.CrossSubmissionEnrichment).Status.Key
            .Should().Be(WorkflowStepActivationStatus.DisabledByDefault);
        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.ReferenceDataEnrichment).Status.Key
            .Should().Be(WorkflowStepActivationStatus.DisabledByDefault);
        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.CdeViewEnrichment).Status.Key
            .Should().Be(WorkflowStepActivationStatus.DisabledByDefault);

        catalog.Pipelines.Should().HaveCount(4);
        catalog.Pipelines.Select(p => p.OperationKind.Key).Should().BeEquivalentTo(
        [
            WorkflowOperationKind.SubmissionDraft,
            WorkflowOperationKind.SubmissionFinalise,
            WorkflowOperationKind.SchemaVerify,
            WorkflowOperationKind.SchemaIngest
        ]);

        var finalisePipeline = catalog.Pipelines.Single(p => p.OperationKind.Key == WorkflowOperationKind.SubmissionFinalise);
        finalisePipeline.PipelineKey.Should().Be(WorkflowDefinition.DefaultPipelineKey);
        finalisePipeline.Steps.Select(s => s.RuntimeAddress).Should().ContainInOrder(
            "Default.json-schema",
            "Default.identifier-extraction",
            "Default.payload-entity-enrichment",
            "Default.cross-submission-enrichment",
            "Default.reference-data-enrichment",
            "Default.cde-view-enrichment",
            "Default.quality-rules");

        catalog.AvailablePipelineKeys.Should().Contain(WorkflowDefinition.DefaultPipelineKey);
    }

    [Fact]
    public async Task GetWorkflowCatalogEndpoint_And_Page_Should_Surface_Schema_Workflow_Overrides()
    {
        // Arrange
        var schemaName = IntegrationEndpointHarness.UniqueName("wf_override");
        await _harness.SubmitAndActivateSchemaAsync(
            schemaName,
            version: 1,
            schemaJson: JsonSchemaFixtures.ValidV1Schema,
            validationPolicy: new SchemaValidationPolicy
            {
                Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
                {
                    [WorkflowStepIds.CrossSubmissionEnrichment] = new(enabled: true)
                }
            });

        // Act — API
        var apiRes = await _harness.Get<GetWorkflowCatalogEndpoint>()
            .HandleAsync(HttpRequestBuilder.Empty(), CancellationToken.None);
        var catalog = apiRes.ShouldBeApiSuccess<GetWorkflowCatalogResult>(StatusCodes.Status200OK);

        // Act — Admin UI page
        var pageRes = await _harness.Get<GetWorkflowsPage>()
            .HandleAsync(HttpRequestBuilder.Empty(), CancellationToken.None);
        var html = WebUtility.HtmlDecode(pageRes.Should().BeOfType<ContentResult>().Subject.Content!);

        // Assert — API
        catalog.SchemaOverrides.Should().Contain(o =>
            o.SchemaName == schemaName &&
            o.Version == 1 &&
            o.LifecycleState.Key == SchemaLifecycleState.Active &&
            o.StepOverrides[WorkflowStepIds.CrossSubmissionEnrichment]);

        catalog.Steps.Single(s => s.StepName == WorkflowStepIds.CrossSubmissionEnrichment)
            .SchemaOptInCount.Should().BeGreaterThanOrEqualTo(1);

        // Assert — Admin UI page
        html.Should().Contain("Workflows & Engines");
        html.Should().Contain("Default.json-schema");
        html.Should().Contain("Default.cross-submission-enrichment");
        html.Should().Contain("Default.quality-rules");
        html.Should().Contain("Enabled (default)");
        html.Should().Contain("Opt-in (default off)");
        html.Should().Contain("jsonlogic");
        html.Should().Contain("cel");
        html.Should().Contain("contract-consistency-analyser");
        html.Should().Contain($"{schemaName} v1");
        html.Should().Contain($"/manage/schemas/{Uri.EscapeDataString(schemaName)}/1/details");
        html.Should().Contain("cross-submission-enrichment: on");
    }

    [Fact]
    public async Task GetWorkflowsPage_WhenFilteredByUnknownPipeline_Should_Render_Empty_Pipeline_Notice_And_Preserve_Filter_Options()
    {
        // Act
        var pageRes = await _harness.Get<GetWorkflowsPage>()
            .HandleAsync(
                new HttpRequestBuilder().WithQuery("pipelineKey", "UnknownPipeline").Build(),
                CancellationToken.None);

        // Assert
        var html = WebUtility.HtmlDecode(pageRes.Should().BeOfType<ContentResult>().Subject.Content!);
        html.Should().Contain("No registered pipelines matched the current filter.");
        html.Should().Contain("""<option value="Default">Default</option>""");
        html.Should().Contain("Clear");
    }
}
