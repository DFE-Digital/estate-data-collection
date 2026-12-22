using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Security.Guards;

/// <summary>
/// Enforces organisation schema and contract-group allowlists for any <see cref="IGuardedRequest"/>
/// declaring a <see cref="SchemaGuardTarget"/> via the caller's resolved <see cref="IActorPolicy"/>.
/// </summary>
public sealed class SchemaAccessSecurityGuard(
    IOptions<ContractGroupOptions> contractGroupOptions
) : SecurityGuardBase<SchemaGuardTarget>
{
    public override int Priority => 20;

    protected override Task<Result> EvaluateAsync(
        SecurityGuardContext guardContext,
        SchemaGuardTarget target,
        CancellationToken cancellationToken)
    {
        if (guardContext.Actor is not { IsAuthenticated: true } ||
            string.IsNullOrWhiteSpace(target.SchemaName))
        {
            return Task.FromResult(Result.Success());
        }

        var effectiveGroup = !string.IsNullOrWhiteSpace(target.ContractGroup)
            ? ContractGroupNames.Normalise(target.ContractGroup)
            : ContractGroupNames.Normalise(contractGroupOptions.Value.DefaultGroup);

        var resource = new SecurityResource(
            ContractGroup: effectiveGroup,
            SchemaName: target.SchemaName.Trim());

        return guardContext.Policy.AuthoriseAsync(guardContext.Actor, resource, cancellationToken);
    }
}
