using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Security.Decorators;

/// <summary>
/// Scrutor decorator over <see cref="IUseCase{TResult, TRequest}"/> (nested inside
/// <c>ExecutionScopeDecorator</c>) that automatically evaluates all applicable
/// <see cref="ISecurityGuard"/> instances in <see cref="ISecurityGuard.Priority"/> order
/// for any request implementing <see cref="IGuardedRequest"/>.
/// Non-guarded requests pass through with zero overhead.
/// </summary>
public sealed class SecurityGuardDecorator<TResult, TRequest>(
    IUseCase<TResult, TRequest> inner,
    IEnumerable<ISecurityGuard> guards,
    IActorPolicyResolver policyResolver,
    IActorContext? actorContext = null
) : IUseCase<TResult, TRequest>
{
    private readonly ISecurityGuard[] _orderedGuards = (guards ?? [])
        .Where(g => g is not null)
        .OrderBy(g => g.Priority)
        .ToArray();

    public async Task<Result<TResult>> ExecuteAsync(
        TRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is not IGuardedRequest guardedRequest || _orderedGuards.Length == 0)
        {
            return await inner.ExecuteAsync(request, cancellationToken);
        }

        var policy = policyResolver.Resolve(actorContext);
        var guardContext = new SecurityGuardContext(
            guardedRequest,
            guardedRequest.SecurityTarget,
            actorContext,
            policy);

        foreach (var guard in _orderedGuards)
        {
            if (!guard.CanEvaluate(guardContext))
            {
                continue;
            }

            var decision = await guard.EvaluateAsync(guardContext, cancellationToken);
            if (decision.IsFailure)
            {
                return decision.Error;
            }
        }

        return await inner.ExecuteAsync(request, cancellationToken);
    }
}
