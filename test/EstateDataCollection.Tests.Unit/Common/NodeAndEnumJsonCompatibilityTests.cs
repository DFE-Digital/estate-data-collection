using System.Text.Json;
using AwesomeAssertions;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Common;

public sealed class NodeAndEnumJsonCompatibilityTests
{
    private static readonly JsonSerializerOptions CamelCaseOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions BlobRegistryOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    [Fact]
    public void SchemaMetadata_Should_Deserialise_Legacy_String_Outcome_In_LastTestRunEngineTraces()
    {
        // Arrange: matches pre-existing .meta.json blobs persisted before Outcome became Node<SubmissionProcessOutcome>
        const string legacyMetaJson = """
        {
          "Name": "edc-school-site",
          "Version": 1,
          "RawJsonSchema": "{}",
          "Sha256Hash": "ABC123",
          "State": 4,
          "LastTestRunPassed": true,
          "LastTestRunEngineTraces": [
            {
              "EngineId": "json-schema",
              "DisplayName": "JSON Schema",
              "Kind": "structural-schema",
              "Description": "Structural check",
              "Outcome": "Succeeded",
              "ItemsEvaluated": 2,
              "ViolationCount": 0,
              "DurationMs": 5,
              "Summary": "All passed"
            },
            {
              "EngineId": "cel",
              "DisplayName": "CEL",
              "Kind": "quality-rule",
              "Description": "CEL rules",
              "Outcome": "ValidationErrorsFound",
              "ItemsEvaluated": 1,
              "ViolationCount": 1,
              "DurationMs": 3,
              "Summary": "1 violation"
            },
            {
              "EngineId": "jsonlogic",
              "DisplayName": "JsonLogic",
              "Kind": "quality-rule",
              "Description": "JsonLogic rules",
              "Outcome": "Skipped",
              "ItemsEvaluated": 0,
              "ViolationCount": 0,
              "DurationMs": 0
            }
          ]
        }
        """;

        // Act
        var metadata = JsonSerializer.Deserialize<SchemaMetadata>(legacyMetaJson, BlobRegistryOptions);

        // Assert
        metadata.Should().NotBeNull();
        metadata!.State.Should().Be(SchemaLifecycleState.Active);
        metadata.LastTestRunEngineTraces.Should().HaveCount(3);

        metadata.LastTestRunEngineTraces![0].Outcome.Key.Should().Be(SubmissionProcessOutcome.Succeeded);
        metadata.LastTestRunEngineTraces[0].Outcome.Name.Should().Be("Succeeded");

        metadata.LastTestRunEngineTraces[1].Outcome.Key.Should().Be(SubmissionProcessOutcome.ValidationErrorsFound);
        metadata.LastTestRunEngineTraces[1].Outcome.Name.Should().Be("ValidationErrorsFound");

        metadata.LastTestRunEngineTraces[2].Outcome.Key.Should().Be(SubmissionProcessOutcome.Skipped);
        metadata.LastTestRunEngineTraces[2].Outcome.Name.Should().Be("Skipped");
    }

    [Theory]
    [InlineData("\"Succeeded\"", SubmissionProcessOutcome.Succeeded, "Succeeded")]
    [InlineData("\"validationerrorsfound\"", SubmissionProcessOutcome.ValidationErrorsFound, "ValidationErrorsFound")]
    [InlineData("0", SubmissionProcessOutcome.Succeeded, "Succeeded")]
    [InlineData("3", SubmissionProcessOutcome.Skipped, "Skipped")]
    [InlineData("""{"key": 1, "name": "Failed"}""", SubmissionProcessOutcome.Failed, "Failed")]
    [InlineData("""{"Key": 2, "Name": "ValidationErrorsFound"}""", SubmissionProcessOutcome.ValidationErrorsFound, "ValidationErrorsFound")]
    [InlineData("""{"key": "Skipped", "name": "Skipped"}""", SubmissionProcessOutcome.Skipped, "Skipped")]
    [InlineData("""{"key": 4}""", SubmissionProcessOutcome.Missing, "Missing")]
    [InlineData("""{"name": "Failed"}""", SubmissionProcessOutcome.Failed, "Failed")]
    public void Node_Should_Deserialise_From_String_Number_Or_Object_Representations(
        string json,
        SubmissionProcessOutcome expectedKey,
        string expectedName)
    {
        // Act
        var node = JsonSerializer.Deserialize<Node<SubmissionProcessOutcome>>(json, CamelCaseOptions);

        // Assert
        node.Should().NotBeNull();
        node!.Key.Should().Be(expectedKey);
        node.Name.Should().Be(expectedName);
    }

    [Fact]
    public void Node_Should_Serialise_Numeric_Key_And_Name_And_RoundTrip_Cleanly()
    {
        // Arrange
        var node = SubmissionProcessOutcome.ValidationErrorsFound.ToNode();

        // Act
        var camelJson = JsonSerializer.Serialize(node, CamelCaseOptions);
        var pascalJson = JsonSerializer.Serialize(node, BlobRegistryOptions);
        var roundTrippedCamel = JsonSerializer.Deserialize<Node<SubmissionProcessOutcome>>(camelJson, CamelCaseOptions);
        var roundTrippedPascal = JsonSerializer.Deserialize<Node<SubmissionProcessOutcome>>(pascalJson, BlobRegistryOptions);

        // Assert
        camelJson.Should().Be("""{"key":2,"name":"ValidationErrorsFound"}""");
        pascalJson.Should().Be("""{"Key":2,"Name":"ValidationErrorsFound"}""");
        roundTrippedCamel.Should().Be(node);
        roundTrippedPascal.Should().Be(node);
    }

    [Theory]
    [InlineData("\"warn\"", RuleSeverity.Warning, "Warning")]
    [InlineData("\"ERROR\"", RuleSeverity.Error, "Error")]
    [InlineData("0", RuleSeverity.Critical, "Critical")]
    [InlineData("""{"key": "warning", "name": "Warning"}""", RuleSeverity.Warning, "Warning")]
    public void Node_RuleSeverity_Should_Support_Legacy_Severity_Aliases(
        string json,
        RuleSeverity expectedKey,
        string expectedName)
    {
        // Act
        var node = JsonSerializer.Deserialize<Node<RuleSeverity>>(json, CamelCaseOptions);

        // Assert
        node.Should().NotBeNull();
        node!.Key.Should().Be(expectedKey);
        node.Name.Should().Be(expectedName);
    }

    [Theory]
    [InlineData("\"Succeeded\"", SubmissionAuditOutcomeStatus.Succeeded)]
    [InlineData("\"savedwithpendingerrors\"", SubmissionAuditOutcomeStatus.SavedWithPendingErrors)]
    [InlineData("3", SubmissionAuditOutcomeStatus.Finalised)]
    [InlineData("\"\"", SubmissionAuditOutcomeStatus.Unknown)]
    [InlineData("null", SubmissionAuditOutcomeStatus.Unknown)]
    [InlineData("\"LegacyCustomOutcome\"", SubmissionAuditOutcomeStatus.Unknown)]
    public void SubmissionAuditOutcome_Should_Deserialise_Legacy_Strings_Ints_And_Empty_Values(
        string statusJson,
        SubmissionAuditOutcomeStatus expected)
    {
        // Arrange
        var json = $$"""{"status": {{statusJson}}, "httpStatus": 200}""";

        // Act
        var outcome = JsonSerializer.Deserialize<SubmissionAuditOutcome>(json, CamelCaseOptions);

        // Assert
        outcome.Should().NotBeNull();
        outcome!.Status.Should().Be(expected);
    }

    [Theory]
    [InlineData("\"Draft\"", SubmissionLifecycleState.Draft)]
    [InlineData("\"Finalised\"", SubmissionLifecycleState.Finalised)]
    [InlineData("1", SubmissionLifecycleState.Draft)]
    [InlineData("2", SubmissionLifecycleState.Finalised)]
    public void IdentifierIndexEntry_Should_Deserialise_Both_String_And_Numeric_Status(
        string statusJson,
        SubmissionLifecycleState expected)
    {
        // Arrange
        var submissionId = Guid.NewGuid();
        var json = $$"""
        {
          "SubmissionId": "{{submissionId}}",
          "SchemaName": "edc",
          "SchemaVersion": 1,
          "Status": {{statusJson}},
          "UpdatedAtUtc": "2026-12-10T10:00:00Z"
        }
        """;

        // Act
        var entry = JsonSerializer.Deserialize<IdentifierIndexEntry>(json, BlobRegistryOptions);

        // Assert
        entry.Should().NotBeNull();
        entry!.Status.Should().Be(expected);
    }
}
