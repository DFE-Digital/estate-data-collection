using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Files.DeleteSubmissionFile;

public sealed record DeleteSubmissionFileRequest(
    Guid SubmissionId,
    Guid FileId
) : IAuditedSubmissionRequest, IGuardedRequest
{
    public string AuditActionName => "DeleteSubmissionFile";
    public Guid InitialSubmissionId => SubmissionId;
    public SecurityGuardTarget SecurityTarget =>
        new SubmissionGuardTarget(SubmissionId);
}
