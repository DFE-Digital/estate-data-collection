using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Files.GetSubmissionFile;

public sealed record GetSubmissionFileRequest(
    Guid SubmissionId,
    Guid FileId,
    string? IfNoneMatch = null
) : IAuditedSubmissionRequest
{
    public string AuditActionName => "GetSubmissionFile";
    public Guid InitialSubmissionId => SubmissionId;
}
