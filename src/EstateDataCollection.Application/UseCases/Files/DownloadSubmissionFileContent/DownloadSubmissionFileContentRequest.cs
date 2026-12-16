using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Files.DownloadSubmissionFileContent;

public sealed record DownloadSubmissionFileContentRequest(
    Guid SubmissionId,
    Guid FileId
) : IAuditedSubmissionRequest
{
    public string AuditActionName => "DownloadSubmissionFileContent";
    public Guid InitialSubmissionId => SubmissionId;
}
