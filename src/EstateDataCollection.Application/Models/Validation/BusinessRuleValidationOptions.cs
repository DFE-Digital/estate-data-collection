using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Models.Validation;

/// <summary>
/// Consolidated options passed to <see cref="Abstraction.Validation.IBusinessLogicValidator"/> for extended rule evaluation.
/// </summary>
public sealed record BusinessRuleValidationOptions(
    IReadOnlyDictionary<string, JsonNode?>? AdditionalAmbientContext = null,
    double? NumericToleranceOverride = null,
    DialectAttachmentBag? DialectAttachments = null,
    SchemaValidationPolicy? ValidationPolicy = null,
    WorkflowOperationKind? OperationKind = null,
    SchemaFilePolicy? FilePolicy = null,
    JsonNode? PreparsedRootNode = null);
