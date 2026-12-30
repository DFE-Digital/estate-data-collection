using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Security.Policies;

/// <summary>
/// Governing <see cref="Abstraction.Security.IActorPolicy"/> for Surveyor Organisations (SO).
/// Enforces strict same-organisation tenant isolation across submission and file operations
/// (stable across rotated OAuth/FaUAPI credentials via canonical <see cref="ActorEnvelope.OrgKey"/>)
/// and schema/contract-group allowlist scoping on submission creation.
/// </summary>
public sealed class SurveyorActorPolicy(
    IOptions<ActorPolicyOptions>? policyOptions = null
) : ActorPolicyBase(policyOptions)
{
    public const string Name = "surveyor";

    public override int Priority => 50;

    public override ActorType ActorType => ActorType.Surveyor;

    public override string PolicyName => Name;
}
