using EstateDataCollection.Application.Abstraction;

namespace EstateDataCollection.Application.Workflow.Events;

/// <summary>
/// Event raised when a caller initiates a file attachment upload (<c>POST /api/submissions/{id}/files</c>)
/// to execute the <c>file-upload-preflight</c> pipeline (ADR 0031, ADR 0033).
/// </summary>
public sealed record FileUploadRequestedEvent(
    Guid SubmissionId,
    Guid FileId) : IEvent;
