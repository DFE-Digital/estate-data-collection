using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;

public sealed record FinaliseSubmissionRequest(
    Guid SubmissionId) : IAuditedSubmissionRequest, IGuardedRequest
{
    string IAuditedSubmissionRequest.AuditActionName => "FinaliseSubmission";

    Guid IAuditedSubmissionRequest.InitialSubmissionId => SubmissionId;

    SecurityGuardTarget IGuardedRequest.SecurityTarget =>
        new SubmissionGuardTarget(SubmissionId);
}
