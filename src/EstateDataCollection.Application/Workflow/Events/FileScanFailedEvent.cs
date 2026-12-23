using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Workflow.Events;

/// <summary>
/// Event raised when Microsoft Defender for Storage returns <c>NotScanned</c>, <c>Error</c>, or an unknown verdict,
/// triggering the <c>file-scan-failed-triage</c> pipeline (ADR 0031, ADR 0033).
/// </summary>
public sealed record FileScanFailedEvent(
    Guid SubmissionId,
    Guid FileId,
    FileScanVerdict Verdict,
    string? DefenderCorrelationId,
    string? FailureDetail) : IEvent;