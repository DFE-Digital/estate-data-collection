using EstateDataCollection.Application.Abstraction;

namespace EstateDataCollection.Application.Workflow.Events;

/// <summary>
/// Domain notification event dispatched after clean files are promoted into <c>processed/{bundlePrefix}files/</c>.
/// </summary>
public sealed record FilePromotedEvent(
    Guid SubmissionId,
    Guid FileId,
    string ProcessedBlobName,
    string Sha256,
    long ActualSizeBytes) : IEvent;