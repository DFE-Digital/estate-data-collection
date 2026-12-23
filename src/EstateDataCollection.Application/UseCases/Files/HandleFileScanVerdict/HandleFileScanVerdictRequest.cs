using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.UseCases.Files.HandleFileScanVerdict;

public sealed record HandleFileScanVerdictRequest(
    Guid SubmissionId,
    Guid FileId,
    string LandingBlobName,
    FileScanVerdict Verdict,
    string? ScannedETag = null,
    string? DefenderCorrelationId = null,
    IReadOnlyList<string>? MalwareNames = null,
    string? RawScanResultType = null,
    string? FailureDetail = null,
    DateTimeOffset? OccurredAtUtc = null
) : IAuditedSubmissionRequest
{
    public string AuditActionName => "HandleFileScanVerdict";
    public Guid InitialSubmissionId => SubmissionId;
    public ExecutionTriggerKind TriggerKind => ExecutionTriggerKind.Event;
}
