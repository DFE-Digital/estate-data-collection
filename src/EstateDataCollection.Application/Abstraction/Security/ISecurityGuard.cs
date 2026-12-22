using EstateDataCollection.Application.Security.Context;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Security;

/// <summary>
/// Pluggable pre-execution security guard evaluated automatically by <c>SecurityGuardDecorator</c>
/// before a guarded use case runs.
/// </summary>
public interface ISecurityGuard
{
    /// <summary>
    /// Execution order (lower value runs first).
    /// </summary>
    int Priority { get; }

    /// <summary>
    /// Returns <see langword="true"/> if this guard applies to the supplied <see cref="SecurityGuardContext"/>.
    /// </summary>
    bool CanEvaluate(SecurityGuardContext guardContext);

    /// <summary>
    /// Evaluates the security constraint for the current invocation.
    /// Returning a failure short-circuits use-case execution and records the rejection in <c>ExecutionScope</c>.
    /// </summary>
    Task<Result> EvaluateAsync(
        SecurityGuardContext guardContext,
        CancellationToken cancellationToken = default);
}
