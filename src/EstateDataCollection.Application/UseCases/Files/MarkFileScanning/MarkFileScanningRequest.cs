using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Files.MarkFileScanning;

public sealed record MarkFileScanningRequest(
    Guid SubmissionId,
    Guid FileId,
    string LandingBlobName,
    DateTimeOffset? OccurredAtUtc = null
) : IAuditedSubmissionRequest
{
    public string AuditActionName => "MarkFileScanning";
    public Guid InitialSubmissionId => SubmissionId;
    public ExecutionTriggerKind TriggerKind => ExecutionTriggerKind.Event;
}
