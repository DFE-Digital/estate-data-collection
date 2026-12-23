using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Workflow.ContextItems;

/// <summary>
/// Typed workflow context item carrying the resolved schema contract and its effective validation policy (ADR 0031).
/// Attached by schema-backed pipelines without requiring non-schema pipelines to populate nullable schema fields.
/// </summary>
public sealed record SchemaContextItem(
    ResolvedSchema Schema,
    SchemaValidationPolicy Policy,
    SchemaFilePolicy? FilePolicy = null) : IWorkflowContextItem;
