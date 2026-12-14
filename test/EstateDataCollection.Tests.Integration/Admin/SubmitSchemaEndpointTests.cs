using AwesomeAssertions;
using EstateDataCollection.Application.UseCases.Schemas.SubmitSchema;
using EstateDataCollection.AzureFunctions.Admin.Models.Dtos;
using EstateDataCollection.AzureFunctions.Admin.Routes.Api;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Tests.Common.Builders;
using EstateDataCollection.Tests.Common.Fixtures;
using EstateDataCollection.Tests.Integration.Builders;
using EstateDataCollection.Tests.Integration.Extensions;
using EstateDataCollection.Tests.Integration.Fixtures;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace EstateDataCollection.Tests.Integration.Admin;

[Collection("AzuriteCollection")]
public sealed class SubmitSchemaEndpointTests(AzuriteFixture fixture)
    : IDisposable
{
    private readonly IntegrationEndpointHarness<PostSubmitSchemaEndpoint> _harness = new(fixture);
    public void Dispose() => _harness.Dispose();

    [Theory]
    [InlineData("")]
    [InlineData("{not-valid-json")]
    [InlineData("""{"schemaJson": null, "odcsYaml": null}""")]
    public async Task When_Body_Is_Empty_Malformed_Or_Missing_Schema_Should_Return_400_BadRequest(string rawBody)
    {
        // Arrange
        var request = HttpRequestBuilder.FromRaw(rawBody);

        // Act
        var result = await _harness.Endpoint.HandleAsync(
            request, "bad_submit_schema", 1, CancellationToken.None);

        // Assert
        result.ShouldHaveStatusCode(StatusCodes.Status400BadRequest);
    }

    [Fact]
    public async Task When_Same_Schema_Version_Submitted_Twice_Should_Return_409_Conflict()
    {
        // Arrange
        var schemaName = IntegrationEndpointHarness.UniqueName("dup_schema");
        var dto = new SubmitSchemaBodyDto(SchemaJson: JsonSchemaFixtures.ValidV1Schema);

        var first = await _harness.Endpoint.HandleAsync(
            HttpRequestBuilder.FromJson(dto), schemaName, 1, CancellationToken.None);
        first.ShouldHaveStatusCode(StatusCodes.Status201Created);

        // Act
        var duplicate = await _harness.Endpoint.HandleAsync(
            HttpRequestBuilder.FromJson(dto), schemaName, 1, CancellationToken.None);

        // Assert
        duplicate.ShouldHaveStatusCode(StatusCodes.Status409Conflict);
    }

    [Fact]
    public async Task When_Raw_Odcs_Yaml_Submitted_With_Urn_Headers_Should_Not_Persist_IdentifierConfig()
    {
        // Arrange
        var schemaName = IntegrationEndpointHarness.UniqueName("yaml_hdr");
        var rawOdcsYaml = new OdcsContractYamlBuilder()
            .WithId("edc-yaml-hdr")
            .WithName("YamlHeaderTest")
            .WithNestedSchoolUrn()
            .Build();

        var http = new HttpRequestBuilder()
            .WithRawBody(rawOdcsYaml, "application/yaml")
            .WithFileName("edc-school-site.odcs.yaml")
            .WithUrnHeaders("/school/urn", required: true)
            .Build();

        // Act
        var result = await _harness.Endpoint.HandleAsync(http, schemaName, 1, CancellationToken.None);

        // Assert
        var data = result.ShouldBeApiSuccess<SubmitSchemaResult>(StatusCodes.Status201Created);
        data.State.Key.Should().Be(SchemaLifecycleState.Invalid);
        data.EffectiveFromUtc.Should().BeNull();
        data.HasErrorReport.Should().BeTrue();
        data.IdentifierConfig.Should().NotBeNull();
        data.IdentifierConfig!.Type.Should().Be(SchemaIdentifierConfig.NoneType);
        data.IdentifierConfig.JsonPointer.Should().Be("/school/urn");
        data.IdentifierConfig.Required.Should().BeTrue();
    }
}
