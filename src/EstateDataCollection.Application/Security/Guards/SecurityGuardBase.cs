using EstateDataCollection.Application.Abstraction.Security;
using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Application.Security.Targets;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Security.Guards;

/// <summary>
/// Base class for typed <see cref="ISecurityGuard"/> implementations targeting a specific
/// <see cref="SecurityGuardTarget"/> subtype. Automates <see cref="CanEvaluate"/> matching
/// and typed target dispatch so guards focus strictly on loading and authorising their resource.
/// </summary>
public abstract class SecurityGuardBase<TTarget> : ISecurityGuard
    where TTarget : SecurityGuardTarget
{
    public abstract int Priority { get; }

    public bool CanEvaluate(SecurityGuardContext guardContext) =>
        guardContext.Target is TTarget;

    public Task<Result> EvaluateAsync(
        SecurityGuardContext guardContext,
        CancellationToken cancellationToken = default)
    {
        return guardContext.Target is TTarget target
            ? EvaluateAsync(guardContext, target, cancellationToken)
            : Task.FromResult(Result.Success());
    }

    protected abstract Task<Result> EvaluateAsync(
        SecurityGuardContext guardContext,
        TTarget target,
        CancellationToken cancellationToken);
}
