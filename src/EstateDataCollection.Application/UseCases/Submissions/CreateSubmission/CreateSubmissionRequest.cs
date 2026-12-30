using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Application.UseCases.Submissions.Audit;

namespace EstateDataCollection.Application.UseCases.Submissions.CreateSubmission;

public sealed record CreateSubmissionRequest(
    string SchemaName,
    int? Version,
    string? IdempotencyKey = null) : IAuditedSubmissionRequest, IGuardedRequest
{
    string IAuditedSubmissionRequest.AuditActionName => "CreateSubmission";

    Guid IAuditedSubmissionRequest.InitialSubmissionId => Guid.Empty;

    SecurityGuardTarget IGuardedRequest.SecurityTarget =>
        new SchemaGuardTarget(SchemaName);
}
