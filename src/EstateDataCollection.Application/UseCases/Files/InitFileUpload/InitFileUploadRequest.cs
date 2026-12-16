using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Files.InitFileUpload;

public sealed record InitFileUploadRequest(
    Guid SubmissionId,
    string? FileName,
    string? ContentType,
    long SizeBytes,
    string? Category = null,
    IReadOnlyDictionary<string, string>? ClientMetadata = null,
    string? CorrelationId = null
) : IAuditedSubmissionRequest
{
    public string AuditActionName => "InitFileUpload";
    public Guid InitialSubmissionId => SubmissionId;
}
