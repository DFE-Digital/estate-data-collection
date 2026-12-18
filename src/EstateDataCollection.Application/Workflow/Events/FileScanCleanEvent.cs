using EstateDataCollection.Application.Abstraction;

namespace EstateDataCollection.Application.Workflow.Events;

/// <summary>
/// Event raised when Microsoft Defender for Storage returns a clean verdict (<c>No threats found</c>),
/// triggering the <c>file-clean-triage</c> pipeline (ADR 0031, ADR 0033).
/// </summary>
public sealed record FileScanCleanEvent(
    Guid SubmissionId,
    Guid FileId,
    string? ScannedETag,
    string? DefenderCorrelationId) : IEvent;