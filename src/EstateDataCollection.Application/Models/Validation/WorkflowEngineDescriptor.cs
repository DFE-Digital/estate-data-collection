namespace EstateDataCollection.Application.Models.Validation;

/// <summary>
/// Declarative self-description emitted by an isolated validation engine so callers,
/// telemetry, and admin tooling can inspect active engines without runtime reflection.
/// </summary>
public sealed record WorkflowEngineDescriptor(
    string EngineId,
    string DisplayName,
    string Kind,
    string Description);
