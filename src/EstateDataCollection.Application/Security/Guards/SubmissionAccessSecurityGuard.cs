using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Security.Guards;

/// <summary>
/// Automatically loads, caches on <see cref="ExecutionScope"/>, validates any expected contract-group
/// route cluster, and authorises the target <see cref="SubmissionSession"/> for every
/// <see cref="IGuardedRequest"/> declaring a <see cref="SubmissionGuardTarget"/> before the inner
/// use case executes (zero duplicate storage reads; audited 403 rejections).
/// </summary>
public sealed class SubmissionAccessSecurityGuard(
    ISubmissionInfrastructure submissionInfrastructure,
    ISubmissionEvaluationService evaluationService
) : SecurityGuardBase<SubmissionGuardTarget>
{
    public override int Priority => 30;

    protected override async Task<Result> EvaluateAsync(
        SecurityGuardContext guardContext,
        SubmissionGuardTarget target,
        CancellationToken cancellationToken)
    {
        var sessionResult = await ExecutionScope.GetOrLoadAsync(
            target.SubmissionId,
            submissionInfrastructure,
            evaluationService,
            cancellationToken);

        if (sessionResult.IsFailure)
        {
            return sessionResult.Error;
        }

        var session = sessionResult.Value;

        if (!string.IsNullOrWhiteSpace(target.ContractGroup))
        {
            var expectedGroup = ContractGroupNames.Normalise(target.ContractGroup);
            var actualGroup = ContractGroupNames.Normalise(session.SchemaGroup);
            if (!string.Equals(expectedGroup, actualGroup, StringComparison.OrdinalIgnoreCase))
            {
                ExecutionScope.Current?.SetAuditOutcome(
                    outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
                    httpStatus: 403,
                    message: ErrorMessages.SubmissionAccessDenied);

                return Error.Forbidden(ErrorCodes.SubmissionAccessDenied);
            }
        }

        if (guardContext.Actor is null)
        {
            return Result.Success();
        }

        if (!guardContext.Actor.IsAuthenticated)
        {
            if (string.IsNullOrWhiteSpace(session.OwnerOrgKey))
            {
                return Result.Success();
            }

            ExecutionScope.Current?.SetAuditOutcome(
                outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
                httpStatus: 403,
                message: ErrorMessages.SubmissionAccessDenied);

            return Error.Forbidden(ErrorCodes.SubmissionAccessDenied);
        }

        var resource = new SecurityResource(
            OwnerOrgKey: session.OwnerOrgKey,
            ContractGroup: session.SchemaGroup,
            Entity: session);

        return await guardContext.Policy.AuthoriseAsync(guardContext.Actor, resource, cancellationToken);
    }
}
