using EstateDataCollection.Application.Abstraction;

namespace EstateDataCollection.Application.Workflow.Events;

/// <summary>
/// Event raised when Microsoft Defender for Storage returns a <c>Malicious</c> verdict,
/// triggering the <c>file-malicious-triage</c> pipeline (ADR 0031, ADR 0033).
/// </summary>
public sealed record FileScanMaliciousEvent(
    Guid SubmissionId,
    Guid FileId,
    string? ScannedETag,
    string? DefenderCorrelationId,
    IReadOnlyList<string>? MalwareNames) : IEvent;