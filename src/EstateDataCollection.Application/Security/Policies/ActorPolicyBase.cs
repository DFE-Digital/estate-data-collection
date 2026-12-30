using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Security.Policies;

/// <summary>
/// Shared base class for concrete <see cref="IActorPolicy"/> implementations.
/// Handles baseline authentication and active organisation posture checks, automatic trait-based
/// resource authorisation (<see cref="SecurityResource.OwnerOrgKey"/>, <see cref="SecurityResource.ContractGroup"/>,
/// <see cref="SecurityResource.SchemaName"/>), and consistent audit rejection recording.
/// </summary>
public abstract class ActorPolicyBase(IOptions<ActorPolicyOptions>? policyOptions = null) : IActorPolicy
{
    private readonly bool _allowLegacyUnownedSubmissions =
        policyOptions?.Value?.AllowLegacyUnownedSubmissions ?? true;
    public abstract int Priority { get; }

    public abstract ActorType ActorType { get; }

    public abstract string PolicyName { get; }

    public virtual bool IsMatch(IActorContext actor)
    {
        return actor is { IsAuthenticated: true } && actor.ActorType == ActorType;
    }

    public virtual Task<Result> CanAccessAsync(
        IActorContext actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (!actor.IsAuthenticated)
        {
            return Task.FromResult<Result>(Error.Unauthorised(
                "Auth.Unauthorised",
                "An authenticated actor is required."));
        }

        if (actor.ActorEnvelope is { IsActive: false } envelope)
        {
            return Task.FromResult(envelope.Status == OrganisationStatus.Revoked
                ? RejectOrganisation(ErrorCodes.OrganisationRevoked, ErrorMessages.OrganisationRevoked)
                : RejectOrganisation(ErrorCodes.OrganisationSuspended, ErrorMessages.OrganisationSuspended));
        }

        return Task.FromResult(Result.Success());
    }

    public async Task<Result> AuthoriseAsync(
        IActorContext actor,
        SecurityResource resource,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(resource);

        var baseline = await CanAccessAsync(actor, cancellationToken);
        if (baseline.IsFailure)
        {
            return baseline;
        }

        return await AuthoriseResourceAsync(actor, resource, cancellationToken);
    }

    /// <summary>
    /// Evaluates resource traits automatically (same-organisation ownership, contract-group allowlist,
    /// and schema allowlist). Derived policies may override to customise behaviour or inspect
    /// <see cref="SecurityResource.Entity"/> without adding resource-kind enums or switches.
    /// </summary>
    protected virtual Task<Result> AuthoriseResourceAsync(
        IActorContext actor,
        SecurityResource resource,
        CancellationToken cancellationToken)
    {
        if (!IsSameOrganisationOrLegacy(resource.OwnerOrgKey, actor, _allowLegacyUnownedSubmissions))
        {
            return Task.FromResult(RejectSubmissionAccess());
        }

        var groupResult = AuthoriseContractGroupScope(actor, resource.ContractGroup);
        if (groupResult.IsFailure)
        {
            return Task.FromResult(groupResult);
        }

        var schemaResult = AuthoriseSchemaScope(actor, resource.SchemaName);
        if (schemaResult.IsFailure)
        {
            return Task.FromResult(schemaResult);
        }

        return Task.FromResult(Result.Success());
    }

    protected static bool IsSameOrganisationOrLegacy(
        string? ownerOrgKey,
        IActorContext actor,
        bool allowLegacyUnownedSubmissions = true)
    {
        if (string.IsNullOrWhiteSpace(ownerOrgKey))
        {
            return allowLegacyUnownedSubmissions;
        }

        if (!actor.IsAuthenticated)
        {
            return false;
        }

        var resourceOwner = NormaliseOrgKeyForComparison(ownerOrgKey);
        var callerOwner = NormaliseOrgKeyForComparison(actor.GetOwnerOrganisationKey());

        return !string.IsNullOrWhiteSpace(callerOwner) &&
               string.Equals(resourceOwner, callerOwner, StringComparison.OrdinalIgnoreCase);
    }

    protected static Result AuthoriseContractGroupScope(
        IActorContext actor,
        string? contractGroup)
    {
        if (actor.ActorEnvelope is not { } envelope || string.IsNullOrWhiteSpace(contractGroup))
        {
            return Result.Success();
        }

        if (!envelope.IsContractGroupAllowed(contractGroup))
        {
            ExecutionScope.Current?.SetAuditOutcome(
                outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
                httpStatus: 403,
                message: ErrorMessages.OrganisationContractGroupNotAllowed.FormatWith(new { ContractGroup = contractGroup }));

            return Error.Forbidden(
                ErrorCodes.OrganisationContractGroupNotAllowed,
                new { ContractGroup = contractGroup });
        }

        return Result.Success();
    }

    protected static Result AuthoriseSchemaScope(
        IActorContext actor,
        string? schemaName)
    {
        if (actor.ActorEnvelope is not { } envelope || string.IsNullOrWhiteSpace(schemaName))
        {
            return Result.Success();
        }

        if (!envelope.IsSchemaAllowed(schemaName))
        {
            ExecutionScope.Current?.SetAuditOutcome(
                outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
                httpStatus: 403,
                message: ErrorMessages.OrganisationSchemaNotAllowed.FormatWith(new { SchemaName = schemaName }));

            return Error.Forbidden(
                ErrorCodes.OrganisationSchemaNotAllowed,
                new { SchemaName = schemaName });
        }

        return Result.Success();
    }

    protected static Result RejectSubmissionAccess()
    {
        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
            httpStatus: 403,
            message: ErrorMessages.SubmissionAccessDenied);

        return Error.Forbidden(ErrorCodes.SubmissionAccessDenied);
    }

    private static Result RejectOrganisation(ErrorCodes errorCode, string message)
    {
        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
            httpStatus: 403,
            message: message);

        return Error.Forbidden(errorCode);
    }

    protected static string NormaliseOrgKeyForComparison(string rawKey)
    {
        var normalised = OrganisationEnvelope.NormaliseOrgKey(rawKey);
        return string.IsNullOrWhiteSpace(normalised) ? rawKey.Trim() : normalised;
    }
}
