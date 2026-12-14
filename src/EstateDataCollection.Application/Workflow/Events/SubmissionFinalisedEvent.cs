using EstateDataCollection.Application.Abstraction;

namespace EstateDataCollection.Application.Workflow.Events;

/// <summary>
/// Domain event raised after a submission has passed strict validation and been promoted to processed storage.
/// </summary>
public sealed record SubmissionFinalisedEvent(
    Guid SubmissionId,
    string SchemaName,
    int SchemaVersion,
    string SchemaGroup,
    string ProcessedBlobUri
) : IEvent;
