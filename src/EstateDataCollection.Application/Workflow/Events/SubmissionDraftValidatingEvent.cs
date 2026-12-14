using EstateDataCollection.Application.Abstraction;

namespace EstateDataCollection.Application.Workflow.Events;

/// <summary>
/// Event raised when an incremental draft submission payload is being validated.
/// </summary>
public sealed record SubmissionDraftValidatingEvent(Guid? SubmissionId = null) : IEvent;
