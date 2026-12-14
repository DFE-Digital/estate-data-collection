using EstateDataCollection.Application.Abstraction;

namespace EstateDataCollection.Application.Workflow.Dispatch.Models;

/// <summary>
/// Generic ad-hoc <see cref="IEvent"/> envelope raised by an endpoint, event handler, or use case
/// to trigger direct or queued pipelines dynamically by event name.
/// </summary>
public sealed record PipelineEvent(
    string EventName,
    string? PayloadJson = null,
    Guid? SubmissionId = null,
    IReadOnlyDictionary<string, string>? ScopeContext = null
) : IEvent;