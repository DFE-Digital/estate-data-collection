using AwesomeAssertions;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Infrastructure.Workflow.Engines;
using EstateDataCollection.Tests.Common.Fixtures;
using EstateDataCollection.Tests.Unit.TestHelpers;
using Json.Schema;
using Xunit;

namespace EstateDataCollection.Tests.Unit.Infrastructure;

public class JsonSchemaNetValidatorTests
{
    private readonly JsonSchemaNetValidator _sut = TestValidationFactory.CreateJsonSchemaValidator();

    [Fact]
    public async Task When_Payload_Conforms_To_Schema_It_Should_Return_Valid_Result()
    {
        // Arrange
        var schema = JsonSchema.FromText(JsonSchemaFixtures.ValidV1Schema);

        // Act
        var result = await _sut.ValidateAsync(SurveyPayloadFixtures.ValidPayloadJson, schema);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsValid.Should().BeTrue();
        result.Value.Errors.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task When_Required_Properties_Are_Missing_It_Should_Flag_Validation_Errors()
    {
        // Arrange
        var schema = JsonSchema.FromText(JsonSchemaFixtures.ValidV1Schema);

        // Act
        var result = await _sut.ValidateAsync(SurveyPayloadFixtures.MissingUrnJson, schema);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsValid.Should().BeFalse();
        result.Value.Errors.Should().Contain(e => e.Message.Contains("urn") || e.Message.Contains("required"));
    }

    [Fact]
    public async Task When_Undeclared_Properties_Are_Passed_It_Should_Reject_Under_Closed_Schema_Rule()
    {
        // Arrange
        var schema = JsonSchema.FromText(JsonSchemaFixtures.ValidV1Schema);

        // Act
        var result = await _sut.ValidateAsync(SurveyPayloadFixtures.AdditionalPropertyJson, schema);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value.IsValid.Should().BeFalse();
        result.Value.Errors.Should().Contain(e => e.Message.Contains("unexpected_extra_field") || e.Message.Contains("additionalProperties") || e.PropertyPath.Contains("unexpected_extra_field"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task When_Payload_String_Is_Empty_Or_Whitespace_It_Should_Return_Empty_Payload_Error(string emptyPayload)
    {
        // Arrange
        var schema = JsonSchema.FromText(JsonSchemaFixtures.ValidV1Schema);

        // Act
        var result = await _sut.ValidateAsync(emptyPayload, schema);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Json.Empty");
    }

    [Fact]
    public async Task When_Payload_Has_Malformed_Json_Syntax_It_Should_Return_Json_Malformed_Error()
    {
        // Arrange
        var schema = JsonSchema.FromText(JsonSchemaFixtures.ValidV1Schema);
        var brokenJson = "{ \"urn\": 12345, missing_quotes_and_braces: ";

        // Act
        var result = await _sut.ValidateAsync(brokenJson, schema);

        // Assert
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Json.Malformed");
    }

    [Fact]
    public async Task Compiling_Multiple_Schemas_With_Identical_Id_And_Internal_Refs_Should_Not_Collide_And_Should_Validate_Independently()
    {
        // Arrange
        const string v1SchemaJson = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "https://education.gov.uk/schemas/edc/validator-duplicate-id.schema.json",
          "type": "object",
          "additionalProperties": false,
          "required": ["urn"],
          "properties": {
            "urn": { "$ref": "#/$defs/urn" }
          },
          "$defs": {
            "urn": { "type": "integer", "minimum": 100000 }
          }
        }
        """;

        const string v2SchemaJson = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "https://education.gov.uk/schemas/edc/validator-duplicate-id.schema.json",
          "type": "object",
          "additionalProperties": false,
          "required": ["urn", "name"],
          "properties": {
            "urn": { "$ref": "#/$defs/urn" },
            "name": { "type": "string", "minLength": 1 }
          },
          "$defs": {
            "urn": { "type": "integer", "minimum": 100000 }
          }
        }
        """;

        var schemaV1 = JsonSchemaCompiler.Compile(v1SchemaJson);
        var schemaV1Reloaded = JsonSchemaCompiler.Compile(v1SchemaJson);
        var schemaV2 = JsonSchemaCompiler.Compile(v2SchemaJson);

        // Act & Assert
        (await _sut.ValidateAsync("""{"urn":123456}""", schemaV1)).Value.IsValid.Should().BeTrue();
        (await _sut.ValidateAsync("""{"urn":99}""", schemaV1Reloaded)).Value.IsValid.Should().BeFalse();
        (await _sut.ValidateAsync("""{"urn":123456}""", schemaV2)).Value.IsValid.Should().BeFalse();
        (await _sut.ValidateAsync("""{"urn":123456,"name":"Test School"}""", schemaV2)).Value.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task Compiling_Draft07_Schemas_With_Identical_Id_And_Definitions_Ref_Should_Not_Collide()
    {
        // Arrange
        const string draft07SchemaJson = """
        {
          "$schema": "http://json-schema.org/draft-07/schema#",
          "$id": "https://education.gov.uk/schemas/edc/validator-draft07-duplicate-id.schema.json",
          "type": "object",
          "additionalProperties": false,
          "required": ["urn"],
          "properties": {
            "urn": { "$ref": "#/definitions/urn" }
          },
          "definitions": {
            "urn": { "type": "integer", "minimum": 100000 }
          }
        }
        """;

        var first = JsonSchemaCompiler.Compile(draft07SchemaJson);
        var second = JsonSchemaCompiler.Compile(draft07SchemaJson);

        // Act & Assert
        (await _sut.ValidateAsync("""{"urn":123456}""", first)).Value.IsValid.Should().BeTrue();
        (await _sut.ValidateAsync("""{"urn":123456}""", second)).Value.IsValid.Should().BeTrue();
        (await _sut.ValidateAsync("""{"urn":42}""", second)).Value.IsValid.Should().BeFalse();
    }
}
