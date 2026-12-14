using EstateDataCollection.Application.Abstraction;

namespace EstateDataCollection.Application.Workflow.Events;

/// <summary>
/// Event raised when a draft submission's readiness or detail status is being evaluated.
/// </summary>
public sealed record SubmissionStatusCheckingEvent(Guid? SubmissionId = null) : IEvent;
