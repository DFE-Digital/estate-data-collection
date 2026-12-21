using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Organisations;

/// <summary>
/// Central cross-organisation tenant isolation guard for Public submission and file endpoints.
/// Enforces that once a <see cref="SubmissionSession"/> records an <see cref="SubmissionSession.OwnerOrgKey"/>,
/// only callers resolving to the same canonical organisation may read or mutate that submission or its files.
/// Legacy sessions with a null/blank <see cref="SubmissionSession.OwnerOrgKey"/> remain accessible for backwards compatibility.
/// </summary>
public static class SubmissionOwnershipGuard
{
    public static Result Authorise(SubmissionSession session, IActorContext? actorContext)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (string.IsNullOrWhiteSpace(session.OwnerOrgKey))
        {
            return Result.Success();
        }

        if (actorContext is null)
        {
            return Result.Success();
        }

        var sessionOwner = NormaliseForComparison(session.OwnerOrgKey);

        if (!actorContext.IsAuthenticated)
        {
            return AccessDenied();
        }

        var callerOwner = NormaliseForComparison(actorContext.GetOwnerOrganisationKey());
        if (string.Equals(sessionOwner, callerOwner, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Success();
        }

        return AccessDenied();
    }

    public static Result CanSchemaCreation(string schemaName, IActorContext? actorContext)
    {
        if (actorContext is not { IsAuthenticated: true, ActorEnvelope: { } envelope })
        {
            return Result.Success();
        }

        if (envelope.IsSchemaAllowed(schemaName))
        {
            return Result.Success();
        }

        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
            httpStatus: 403,
            message: ErrorMessages.OrganisationSchemaNotAllowed.FormatWith(new { SchemaName = schemaName }));

        return Error.Forbidden(
            ErrorCodes.OrganisationSchemaNotAllowed,
            new { SchemaName = schemaName });
    }

    private static Result AccessDenied()
    {
        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
            httpStatus: 403,
            message: ErrorMessages.SubmissionAccessDenied);

        return Error.Forbidden(ErrorCodes.SubmissionAccessDenied);
    }

    private static string NormaliseForComparison(string rawKey)
    {
        var normalised = OrganisationEnvelope.NormaliseOrgKey(rawKey);
        return string.IsNullOrWhiteSpace(normalised) ? rawKey.Trim() : normalised;
    }
}
