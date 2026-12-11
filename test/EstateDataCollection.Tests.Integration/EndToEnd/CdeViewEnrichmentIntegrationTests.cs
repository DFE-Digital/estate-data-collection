using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.UseCases.Schema.ScheduleSchema;
using EstateDataCollection.Application.UseCases.Schema.SubmitSchema;
using EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;
using EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;
using EstateDataCollection.Application.Validators.Workflow;
using EstateDataCollection.Application.Validators.Workflow.Steps;
using EstateDataCollection.AzureFunctions.Admin.Models.Dtos;
using EstateDataCollection.AzureFunctions.Admin.Routes.Api;
using EstateDataCollection.AzureFunctions.Public.Routes;
using EstateDataCollection.Domain.Cde;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Integration.Builders;
using EstateDataCollection.Tests.Integration.Extensions;
using EstateDataCollection.Tests.Integration.Fixtures;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace EstateDataCollection.Tests.Integration.EndToEnd;

[Collection("AzuriteCollection")]
public sealed class CdeViewEnrichmentIntegrationTests(AzuriteFixture fixture) : IAsyncLifetime
{
    private readonly string _cdeViewsContainerName = $"cdeviews{Guid.NewGuid():N}"[..24];
    private IntegrationEndpointHarness _blobStaticHarness = null!;

    private const string SiteSurveySchemaJson = """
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

    public async Task InitializeAsync()
    {
        var container = fixture.Client.GetBlobContainerClient(_cdeViewsContainerName);
        await container.CreateIfNotExistsAsync();

        const string csvContent = """
        urn,site_id,site_name
        012345,SITE-NORTH,"North Primary"
        012345,SITE-SOUTH,"South Annexe"
        999999,SITE-OTHER,"Different Establishment"
        """;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csvContent));
        await container.GetBlobClient("cde/gold/estate_sites.csv").UploadAsync(stream, overwrite: true);

        _blobStaticHarness = new IntegrationEndpointHarness(
            fixture,
            configurationOverrides: new Dictionary<string, string?>
            {
                [$"{CdeViewOptions.SectionName}:Provider"] = nameof(CdeViewProviderKind.BlobStatic),
                [$"{CdeViewOptions.SectionName}:ContainerName"] = _cdeViewsContainerName
            });
    }

    public async Task DisposeAsync()
    {
        _blobStaticHarness.Dispose();
        await fixture.Client.GetBlobContainerClient(_cdeViewsContainerName).DeleteIfExistsAsync();
    }

    [Fact]
    public async Task BlobStaticCdeViewProvider_Should_Validate_Submission_Against_Csv_Table_In_Blob_Storage()
    {
        // Arrange
        var schemaName = IntegrationEndpointHarness.UniqueName("cde_csv");
        var rulesJson = new QualityRulesBuilder()
            .AddCelRule(
                "CDE-SITE-EXISTS",
                "/",
                "Site code must match a registered CDE estate site for this URN",
                "this.siteCode in ambient.cde.estate_sites.map(r, r.site_code)")
            .BuildJson();

        var viewsSetting = JsonNode.Parse("""
        [
          {
            "alias": "estate_sites",
            "viewAddress": "cde.gold.estate_sites",
            "filters": { "urn": "$identifier.value" },
            "mapping": { "urn": "urn", "site_id": "site_code", "site_name": "name" },
            "onUnavailable": "Fail"
          }
        ]
        """)!;

        await _blobStaticHarness.SubmitAndActivateSchemaAsync(
            schemaName,
            version: 1,
            schemaJson: SiteSurveySchemaJson,
            rulesJson: rulesJson,
            identifierConfig: new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true },
            validationPolicy: new SchemaValidationPolicy
            {
                Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
                {
                    [WorkflowStepIds.CdeViewEnrichment] = new(
                        enabled: true,
                        settings: new Dictionary<string, JsonNode?> { [CdeViewEnrichmentWorkflowStep.ViewsSettingKey] = viewsSetting })
                }
            });

        // Act — Valid submission matching filtered CSV row for URN 012345
        var validSubId = await _blobStaticHarness.CreateDraftSubmissionAsync(schemaName, 1);
        var validUpdate = (await _blobStaticHarness.Get<PutUpdateSubmissionEndpoint>().HandleAsync(
                HttpRequestBuilder.FromRaw("""{"urn":"012345","siteCode":"SITE-NORTH"}"""),
                validSubId,
                CancellationToken.None))
            .ShouldBeApiSuccess<UpdateSubmissionResult>(StatusCodes.Status200OK);

        var validFinalise = (await _blobStaticHarness.Get<PostFinaliseSubmissionEndpoint>().HandleAsync(
                HttpRequestBuilder.Empty(),
                validSubId,
                CancellationToken.None))
            .ShouldBeApiSuccess<FinaliseSubmissionResult>(StatusCodes.Status200OK);

        // Act — Invalid submission referencing a site belonging to a different URN (999999)
        var invalidSubId = await _blobStaticHarness.CreateDraftSubmissionAsync(schemaName, 1);
        var invalidUpdate = (await _blobStaticHarness.Get<PutUpdateSubmissionEndpoint>().HandleAsync(
                HttpRequestBuilder.FromRaw("""{"urn":"012345","siteCode":"SITE-OTHER"}"""),
                invalidSubId,
                CancellationToken.None))
            .ShouldBeApiSuccess<UpdateSubmissionResult>(StatusCodes.Status200OK);

        var invalidFinalise = await _blobStaticHarness.Get<PostFinaliseSubmissionEndpoint>().HandleAsync(
            HttpRequestBuilder.Empty(),
            invalidSubId,
            CancellationToken.None);

        // Assert
        validUpdate.IsSuccessful.Should().BeTrue();
        validUpdate.PendingErrors.Should().BeEmpty();
        validFinalise.SubmissionId.Should().Be(validSubId);

        invalidUpdate.IsSuccessful.Should().BeFalse();
        invalidUpdate.PendingErrors.Should().Contain(i => i.RuleId == "CDE-SITE-EXISTS");
        invalidFinalise.ShouldHaveStatusCode(StatusCodes.Status422UnprocessableEntity);
    }

    [Fact]
    public async Task DefaultHost_Should_Register_NullCdeViewProvider_And_FailOver_Gracefully_Under_SkipPolicy()
    {
        // Arrange — default harness without CdeView:Provider setting uses NullCdeViewProvider
        using var defaultHarness = new IntegrationEndpointHarness(fixture);
        var schemaName = IntegrationEndpointHarness.UniqueName("cde_null");

        var viewsSetting = JsonNode.Parse("""
        [
          {
            "alias": "estate_sites",
            "viewAddress": "cde.gold.estate_sites",
            "onUnavailable": "Skip"
          }
        ]
        """)!;

        await defaultHarness.SubmitAndActivateSchemaAsync(
            schemaName,
            version: 1,
            schemaJson: SiteSurveySchemaJson,
            identifierConfig: new SchemaIdentifierConfig { Type = "URN", JsonPointer = "/urn", Required = true },
            validationPolicy: new SchemaValidationPolicy
            {
                Steps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
                {
                    [WorkflowStepIds.CdeViewEnrichment] = new(
                        enabled: true,
                        settings: new Dictionary<string, JsonNode?> { [CdeViewEnrichmentWorkflowStep.ViewsSettingKey] = viewsSetting })
                }
            });

        var subId = await defaultHarness.CreateDraftSubmissionAsync(schemaName, 1);

        // Act
        var update = (await defaultHarness.Get<PutUpdateSubmissionEndpoint>().HandleAsync(
                HttpRequestBuilder.FromRaw("""{"urn":"012345","siteCode":"SITE-NORTH"}"""),
                subId,
                CancellationToken.None))
            .ShouldBeApiSuccess<UpdateSubmissionResult>(StatusCodes.Status200OK);

        // Assert
        update.IsSuccessful.Should().BeTrue();
        update.PendingErrors.Should().BeEmpty();
    }
}
