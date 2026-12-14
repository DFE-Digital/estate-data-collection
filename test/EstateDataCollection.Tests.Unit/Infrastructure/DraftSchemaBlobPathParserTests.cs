using AwesomeAssertions;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Infrastructure.Registry;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Infrastructure;

public sealed class DraftSchemaBlobPathParserTests
{
    [Theory]
    [InlineData("draft-schemas/school-survey/v1.json", "school-survey/v1.json")]
    [InlineData("/draft-schemas/qa-ingest/school-qa.odcs.yaml", "qa-ingest/school-qa.odcs.yaml")]
    [InlineData("  qa-results/output.odcs.yaml  ", "qa-results/output.odcs.yaml")]
    public void NormaliseDraftBlobPath_Should_Strip_Container_Prefix_And_Leading_Slash(string rawPath, string expected)
    {
        DraftSchemaBlobPathParser.NormaliseDraftBlobPath(rawPath, "draft-schemas")
            .Should().Be(expected);
    }

    [Theory]
    [InlineData("school-survey/v1.json", "submission", "school-survey", 1, null, "school-survey/v1")]
    [InlineData("school-survey/v2.odcs.yaml", "submission", "school-survey", 2, null, "school-survey/v2")]
    [InlineData("school-survey/3.rules.json", "submission", "school-survey", 3, null, "school-survey/3")]
    [InlineData("school-survey-v4.odcs.yaml", "submission", "school-survey", 4, null, "school-survey-v4")]
    [InlineData("school_survey_v5.schema.json", "submission", "school_survey", 5, null, "school_survey_v5")]
    [InlineData("school-survey.odcs.yaml", "submission", "school-survey", null, null, "school-survey")]
    public void TryParseDraftBlobPathConvention_LegacyPaths_Should_Default_To_Submission_Group(
        string normalizedPath,
        string expectedGroup,
        string expectedSchemaName,
        int? expectedVersion,
        string? expectedSemVer,
        string expectedBasePrefix)
    {
        DraftSchemaBlobPathParser.TryParseDraftBlobPathConvention(
            normalizedPath,
            out var group,
            out var schemaName,
            out var version,
            out var pathSemVer,
            out var basePrefix);

        group.Should().Be(expectedGroup);
        schemaName.Should().Be(expectedSchemaName);
        version.Should().Be(expectedVersion);
        pathSemVer.Should().Be(expectedSemVer);
        basePrefix.Should().Be(expectedBasePrefix);
    }

    [Theory]
    [InlineData("qa-ingest/school-qa.odcs.yaml", "qa-ingest", "school-qa", null, null, "qa-ingest/school-qa")]
    [InlineData("qa-ingest/v2/school-qa.odcs.yaml", "qa-ingest", "school-qa", 2, null, "qa-ingest/v2/school-qa")]
    [InlineData("qa-ingest/school-qa/v2.odcs.yaml", "qa-ingest", "school-qa", 2, null, "qa-ingest/school-qa/v2")]
    [InlineData("qa-results/1.2.0/output.odcs.yaml", "qa-results", "output", null, "1.2.0", "qa-results/1.2.0/output")]
    [InlineData("qa-results/output/2.0.1.odcs.yaml", "qa-results", "output", null, "2.0.1", "qa-results/output/2.0.1")]
    [InlineData("qa-ingest/school-qa-v3.schema.json", "qa-ingest", "school-qa", 3, null, "qa-ingest/school-qa-v3")]
    [InlineData("QA-Results/v1.4.2/qa-summary.odcs.yml", "qa-results", "qa-summary", null, "1.4.2", "QA-Results/v1.4.2/qa-summary")]
    public void TryParseDraftBlobPathConvention_GroupNamespacedPaths_Should_Extract_Group_SchemaName_And_Version(
        string normalizedPath,
        string expectedGroup,
        string expectedSchemaName,
        int? expectedVersion,
        string? expectedSemVer,
        string expectedBasePrefix)
    {
        DraftSchemaBlobPathParser.TryParseDraftBlobPathConvention(
            normalizedPath,
            out var group,
            out var schemaName,
            out var version,
            out var pathSemVer,
            out var basePrefix);

        group.Should().Be(expectedGroup);
        schemaName.Should().Be(expectedSchemaName);
        version.Should().Be(expectedVersion);
        pathSemVer.Should().Be(expectedSemVer);
        basePrefix.Should().Be(expectedBasePrefix);
    }

    [Fact]
    public void ContractGroupNames_Normalise_Should_Fallback_To_Submission_And_Lowercase()
    {
        ContractGroupNames.Normalise(null).Should().Be(ContractGroupNames.Submission);
        ContractGroupNames.Normalise("   ").Should().Be(ContractGroupNames.Submission);
        ContractGroupNames.Normalise("  QA-Ingest ").Should().Be(ContractGroupNames.QaIngest);
    }
}
