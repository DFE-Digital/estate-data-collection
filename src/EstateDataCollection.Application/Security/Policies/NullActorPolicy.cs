using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Security.Policies;

/// <summary>
/// Pure Null Object fail-closed <see cref="IActorPolicy"/> returned by <see cref="IActorPolicyResolver"/>
/// when an actor is unauthenticated or does not match any registered policy (ADR 0030).
/// </summary>
public sealed class NullActorPolicy : IActorPolicy
{
    public const string Name = "null";

    public static readonly NullActorPolicy Instance = new();

    private NullActorPolicy()
    {
    }

    public int Priority => int.MaxValue;

    public ActorType ActorType => ActorType.Unknown;

    public string PolicyName => Name;

    public bool IsMatch(IActorContext actor) => false;

    public Task<Result> CanAccessAsync(
        IActorContext actor,
        CancellationToken cancellationToken = default)
    {
        if (actor is not { IsAuthenticated: true })
        {
            return Task.FromResult<Result>(Error.Unauthorised(
                "Auth.Unauthorised",
                "An authenticated actor is required."));
        }

        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
            httpStatus: 403,
            message: ErrorMessages.ActorPolicyUnrecognised);

        return Task.FromResult<Result>(Error.Forbidden(ErrorCodes.ActorPolicyUnrecognised));
    }

    public Task<Result> AuthoriseAsync(
        IActorContext actor,
        SecurityResource resource,
        CancellationToken cancellationToken = default)
    {
        return CanAccessAsync(actor, cancellationToken);
    }
}
