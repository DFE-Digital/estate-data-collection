namespace EstateDataCollection.Application.Execution;

/// <summary>
/// Identifies the category of trigger that initiated an <see cref="ExecutionScope"/>.
/// </summary>
public enum ExecutionTriggerKind
{
    /// <summary>
    /// Execution initiated by an HTTP-triggered Azure Function endpoint or API use case.
    /// </summary>
    HttpEndpoint = 0,

    /// <summary>
    /// Execution initiated by an event-driven trigger such as Event Grid or Blob Storage.
    /// </summary>
    Event = 1,

    /// <summary>
    /// Execution initiated by an asynchronous queued pipeline run message.
    /// </summary>
    Queue = 2,

    /// <summary>
    /// Execution initiated directly in-process against a workflow pipeline.
    /// </summary>
    Pipeline = 3,

    /// <summary>
    /// Execution initiated by a dry-run schema verification or regression fixture run.
    /// </summary>
    Verification = 4,

    /// <summary>
    /// Execution initiated internally or directly without an external trigger boundary.
    /// </summary>
    Internal = 5
}
