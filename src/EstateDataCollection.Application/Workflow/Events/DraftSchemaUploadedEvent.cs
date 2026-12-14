using EstateDataCollection.Application.Abstraction;

namespace EstateDataCollection.Application.Workflow.Events;

/// <summary>
/// Event raised when a draft schema contract is uploaded into the draft-schemas container.
/// </summary>
public sealed record DraftSchemaUploadedEvent(
    string BlobPath,
    string? SchemaGroup = null
) : IEvent;
