using System.Net;
using AwesomeAssertions;
using EstateDataCollection.Application.UseCases.Workflow.GetWorkflowCatalog;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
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
            "identifier-access-check",
            "payload-entity-enrichment",
            "cross-submission-enrichment",
            "reference-data-enrichment",
            "cde-view-enrichment",
            "submission-files-enrichment",
            "jsonlogic",
            "cel",
            "unique",
            "contract-consistency-analyser",
            "file-policy-validation",
            "file-quota-check",
            "file-await-external-scan",
            "file-stream-integrity",
            "file-content-validation",
            "file-metadata-inspection",
            "file-malicious-quarantine",
            "file-landing-cleanup",
            "org-security-flag-recording",
            "magic-byte-validator",
            "cad-gis-header-validator",
            "csv-encoding-validator",
            "ooxml-macro-validator",
            "pdf-header-validator",
            "image-metadata-inspector",
            "pdf-metadata-inspector"
        ]);

        catalog.Steps.Select(s => s.StepName).Should().BeEquivalentTo(
        [
            WorkflowStepIds.JsonSchema,
            WorkflowStepIds.IdentifierExtraction,
            WorkflowStepIds.IdentifierAccessCheck,
            WorkflowStepIds.PayloadEntityEnrichment,
            WorkflowStepIds.CrossSubmissionEnrichment,
            WorkflowStepIds.ReferenceDataEnrichment,
            WorkflowStepIds.CdeViewEnrichment,
            WorkflowStepIds.SubmissionFilesEnrichment,
            WorkflowStepIds.QualityRules,
            WorkflowStepIds.FilePolicyValidation,
            WorkflowStepIds.FileQuotaCheck,
            WorkflowStepIds.FileAwaitExternalScan,
            WorkflowStepIds.FileStreamIntegrity,
            WorkflowStepIds.FileContentValidation,
            WorkflowStepIds.FileMetadataInspection,
            WorkflowStepIds.FileMaliciousQuarantine,
            WorkflowStepIds.FileLandingCleanup,
            WorkflowStepIds.OrgSecurityFlagRecording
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

        catalog.Pipelines.Select(p => p.Name).Should().BeEquivalentTo(
        [
            PipelineNames.SubmissionDraft,
            PipelineNames.SubmissionStatus,
            PipelineNames.SubmissionFinalise,
            PipelineNames.SchemaVerify,
            PipelineNames.FileUploadPreflight,
            PipelineNames.FileCleanTriage,
            PipelineNames.FileMaliciousTriage,
            PipelineNames.FileScanFailedTriage
        ]);
        catalog.Pipelines.Should().HaveCount(8);

        var finalisePipeline = catalog.Pipelines.Single(p => p.Name == PipelineNames.SubmissionFinalise);
        finalisePipeline.Mode.Key.Should().Be(WorkflowExecutionMode.Direct);
        finalisePipeline.ErrorPolicy!.Key.Should().Be(WorkflowErrorPolicy.Hard);
        finalisePipeline.Triggers.Should().ContainSingle(t =>
            t.EventName == nameof(SubmissionFinaliseValidatingEvent));
        finalisePipeline.OperationKind!.Key.Should().Be(WorkflowOperationKind.SubmissionFinalise);
        finalisePipeline.Steps.Select(s => s.RuntimeAddress).Should().ContainInOrder(
            "submission-finalise.json-schema",
            "submission-finalise.identifier-extraction",
            "submission-finalise.payload-entity-enrichment",
            "submission-finalise.cross-submission-enrichment",
            "submission-finalise.reference-data-enrichment",
            "submission-finalise.cde-view-enrichment",
            "submission-finalise.quality-rules");

        var statusPipeline = catalog.Pipelines.Single(p => p.Name == PipelineNames.SubmissionStatus);
        statusPipeline.Mode.Key.Should().Be(WorkflowExecutionMode.Direct);
        statusPipeline.ErrorPolicy!.Key.Should().Be(WorkflowErrorPolicy.Soft);
        statusPipeline.Triggers.Should().ContainSingle(t =>
            t.EventName == nameof(SubmissionStatusCheckingEvent));
        statusPipeline.OperationKind!.Key.Should().Be(WorkflowOperationKind.SubmissionStatus);
        statusPipeline.Steps.Select(s => s.RuntimeAddress).Should().ContainInOrder(
            "submission-status.json-schema",
            "submission-status.identifier-extraction",
            "submission-status.payload-entity-enrichment",
            "submission-status.cross-submission-enrichment",
            "submission-status.reference-data-enrichment",
            "submission-status.cde-view-enrichment",
            "submission-status.quality-rules");

        catalog.AvailablePipelineNames.Should().BeEquivalentTo([
            PipelineNames.SubmissionDraft,
            PipelineNames.SubmissionStatus,
            PipelineNames.SubmissionFinalise,
            PipelineNames.SchemaVerify,
            PipelineNames.FileUploadPreflight,
            PipelineNames.FileCleanTriage,
            PipelineNames.FileMaliciousTriage,
            PipelineNames.FileScanFailedTriage
        ]);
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
        html.Should().Contain("Pipelines & Ordered Steps (8)");
        html.Should().Contain("govuk-summary-card");
        html.Should().Contain("data-pipeline=\"submission-finalise\"");
        html.Should().Contain("data-pipeline=\"submission-status\"");
        html.Should().Contain("Ordered Steps");
        html.Should().Contain("View raw pipeline JSON");
        html.Should().Contain("submission-finalise.json-schema");
        html.Should().Contain("submission-finalise.cross-submission-enrichment");
        html.Should().Contain("submission-finalise.quality-rules");
        html.Should().Contain("submission-status.json-schema");
        html.Should().Contain("Direct");
        html.Should().Contain("Hard");
        html.Should().Contain("Soft");
        html.Should().Contain(nameof(SubmissionFinaliseValidatingEvent));
        html.Should().Contain(nameof(SubmissionStatusCheckingEvent));
        html.Should().Contain("Enabled (default)");
        html.Should().Contain("Opt-in (default off)");
        html.Should().Contain("jsonlogic");
        html.Should().Contain("cel");
        html.Should().Contain("contract-consistency-analyser");
        html.Should().Contain($"{schemaName} v1");
        html.Should().Contain($"/manage/contracts/{Uri.EscapeDataString(schemaName)}/1/details");
        html.Should().Contain("cross-submission-enrichment: on");
    }

    [Fact]
    public async Task GetWorkflowsPage_WhenFilteredByUnknownPipeline_Should_Render_Empty_Pipeline_Notice_And_Preserve_Filter_Options()
    {
        // Act
        var pageRes = await _harness.Get<GetWorkflowsPage>()
            .HandleAsync(
                new HttpRequestBuilder().WithQuery("pipelineName", "UnknownPipeline").Build(),
                CancellationToken.None);

        // Assert
        var html = WebUtility.HtmlDecode(pageRes.Should().BeOfType<ContentResult>().Subject.Content!);
        html.Should().Contain("No registered pipelines matched the current filter.");
        html.Should().Contain("""<option value="submission-finalise">submission-finalise</option>""");
        html.Should().Contain("Clear");
    }
}
