using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Files.GetSubmissionFile;

public sealed record GetSubmissionFileRequest(
    Guid SubmissionId,
    Guid FileId,
    string? IfNoneMatch = null
) : IAuditedSubmissionRequest, IGuardedRequest
{
    public string AuditActionName => "GetSubmissionFile";
    public Guid InitialSubmissionId => SubmissionId;
    public SecurityGuardTarget SecurityTarget =>
        new SubmissionGuardTarget(SubmissionId);
}
