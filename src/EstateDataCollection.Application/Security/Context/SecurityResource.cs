namespace EstateDataCollection.Application.Security.Context;

/// <summary>
/// Guard-resolved security traits evaluated automatically by <c>IActorPolicy</c>.
/// Any populated trait (<see cref="OwnerOrgKey"/>, <see cref="ContractGroup"/>, <see cref="SchemaName"/>)
/// is enforced automatically by <c>ActorPolicyBase</c> without resource-kind enums or switch dispatch,
/// while <see cref="Entity"/> exposes the loaded domain object for policies needing custom rules.
/// </summary>
public sealed record SecurityResource(
    string? OwnerOrgKey = null,
    string? ContractGroup = null,
    string? SchemaName = null,
    object? Entity = null);
