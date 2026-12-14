using EstateDataCollection.Application.Abstraction;

namespace EstateDataCollection.Application.Workflow.Events;

/// <summary>
/// Event raised when candidate schema verification or regression test fixtures are evaluated.
/// </summary>
public sealed record SchemaVerificationRequestedEvent : IEvent;
