namespace EstateDataCollection.Application.Workflow.Pipelines.Models;

/// <summary>
/// Identifies the category of trigger that binds to a <see cref="WorkflowDefinition"/>.
/// </summary>
public enum WorkflowTriggerKind
{
    /// <summary>
    /// Triggered by an HTTP-triggered Azure Function endpoint matched by its endpoint name.
    /// </summary>
    Endpoint = 0,

    /// <summary>
    /// Triggered by a domain or infrastructure event such as a blob upload, Event Grid event, or post-finalisation event.
    /// </summary>
    Event = 1,

    /// <summary>
    /// Triggered explicitly or programmatically without an HTTP or event binding (for example manual dispatch).
    /// </summary>
    Manual = 2
}
