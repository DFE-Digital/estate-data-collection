using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Files.ListSubmissionFiles;

public sealed record ListSubmissionFilesRequest(
    Guid SubmissionId,
    string? IfNoneMatch = null,
    string? Category = null,
    bool IncludeDeleted = false
) : IAuditedSubmissionRequest, IGuardedRequest
{
    public string AuditActionName => "ListSubmissionFiles";
    public Guid InitialSubmissionId => SubmissionId;
    public SecurityGuardTarget SecurityTarget =>
        new SubmissionGuardTarget(SubmissionId);
}
