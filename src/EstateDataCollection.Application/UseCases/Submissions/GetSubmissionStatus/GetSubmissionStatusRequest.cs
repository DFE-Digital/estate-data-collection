using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Submissions.GetSubmissionStatus;

public sealed record GetSubmissionStatusRequest(
    Guid SubmissionId,
    string ActionName = "CheckSubmissionStatus") : IAuditedSubmissionRequest, IGuardedRequest
{
    string IAuditedSubmissionRequest.AuditActionName => string.IsNullOrWhiteSpace(ActionName) ? "CheckSubmissionStatus" : ActionName;

    Guid IAuditedSubmissionRequest.InitialSubmissionId => SubmissionId;

    SecurityGuardTarget IGuardedRequest.SecurityTarget =>
        new SubmissionGuardTarget(SubmissionId);
}
