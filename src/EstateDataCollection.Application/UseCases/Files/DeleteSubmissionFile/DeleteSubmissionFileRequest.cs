using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Files.DeleteSubmissionFile;

public sealed record DeleteSubmissionFileRequest(
    Guid SubmissionId,
    Guid FileId
) : IAuditedSubmissionRequest
{
    public string AuditActionName => "DeleteSubmissionFile";
    public Guid InitialSubmissionId => SubmissionId;
}
