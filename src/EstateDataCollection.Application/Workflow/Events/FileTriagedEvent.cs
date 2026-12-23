using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Workflow.Events;

/// <summary>
/// Domain notification event dispatched via <see cref="Dispatch.Interfaces.IPipelineDispatcher.DispatchEventAsync"/>
/// once a file completes Defender triage (clean, malicious, invalid, or scan-failed).
/// Replaces <c>IFileLifecycleNotifier</c> and enables future Phase 3 webhook/SOC queued subscribers.
/// </summary>
public sealed record FileTriagedEvent(
    Guid SubmissionId,
    Guid FileId,
    SubmissionFileStatus Status,
    FileScanVerdict Verdict,
    string OwnerOrgKey) : IEvent;