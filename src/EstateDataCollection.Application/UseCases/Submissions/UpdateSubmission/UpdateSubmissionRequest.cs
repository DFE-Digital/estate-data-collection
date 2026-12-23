using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;

public sealed record UpdateSubmissionRequest(
    Guid SubmissionId,
    string Payload) : IAuditedSubmissionRequest, IGuardedRequest
{
    string IAuditedSubmissionRequest.AuditActionName => "UpdateSubmission";

    Guid IAuditedSubmissionRequest.InitialSubmissionId => SubmissionId;

    SecurityGuardTarget IGuardedRequest.SecurityTarget =>
        new SubmissionGuardTarget(SubmissionId);
}
