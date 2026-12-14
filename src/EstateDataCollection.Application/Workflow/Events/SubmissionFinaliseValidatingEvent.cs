using EstateDataCollection.Application.Abstraction;

namespace EstateDataCollection.Application.Workflow.Events;

/// <summary>
/// Event raised when a submission payload undergoes strict pre-promotion validation prior to finalisation.
/// </summary>
public sealed record SubmissionFinaliseValidatingEvent(Guid? SubmissionId = null) : IEvent;
