namespace EstateDataCollection.Application.Security.Targets;

/// <summary>
/// Resource target for session/submission-scoped operations.
/// Automatically triggers <c>SubmissionAccessSecurityGuard</c> to load, cache on <c>ExecutionScope</c>,
/// verify any expected contract-group cluster, and authorise access via the caller's <c>IActorPolicy</c>.
/// </summary>
public sealed record SubmissionGuardTarget(Guid SubmissionId) : SecurityGuardTarget
{
    public SubmissionGuardTarget(Guid submissionId, string? contractGroup)
        : this(submissionId)
    {
        ContractGroup = contractGroup;
    }
}
