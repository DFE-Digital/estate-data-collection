using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Files.DownloadSubmissionFileContent;

public sealed record DownloadSubmissionFileContentRequest(
    Guid SubmissionId,
    Guid FileId
) : IAuditedSubmissionRequest, IGuardedRequest
{
    public string AuditActionName => "DownloadSubmissionFileContent";
    public Guid InitialSubmissionId => SubmissionId;
    public SecurityGuardTarget SecurityTarget =>
        new SubmissionGuardTarget(SubmissionId);
}
