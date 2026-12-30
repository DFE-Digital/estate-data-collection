using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Files.InitFileUpload;

public sealed record InitFileUploadRequest(
    Guid SubmissionId,
    string? FileName,
    string? ContentType,
    long SizeBytes,
    string? Category = null,
    IReadOnlyDictionary<string, string>? ClientMetadata = null,
    string? CorrelationId = null,
    Guid? ClientFileId = null,
    string? IdempotencyKey = null
) : IAuditedSubmissionRequest, IGuardedRequest
{
    public string AuditActionName => "InitFileUpload";
    public Guid InitialSubmissionId => SubmissionId;
    public SecurityGuardTarget SecurityTarget =>
        new SubmissionGuardTarget(SubmissionId);
}
