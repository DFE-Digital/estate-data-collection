using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Execution;

/// <summary>
/// Pluggable audit persistence sink invoked when an <see cref="ExecutionScope"/> completes.
/// Implementations opt in per scope via <see cref="CanHandle"/> so domain-specific audit stores
/// (such as blob submission audits) remain decoupled from generic execution tracing.
/// </summary>
public interface IExecutionAuditSink : IApplication
{
    bool CanHandle(ExecutionScope scope);

    Task RecordSuccessAsync(ExecutionScope scope, CancellationToken cancellationToken = default);

    Task RecordFailureAsync(ExecutionScope scope, Error error, CancellationToken cancellationToken = default);
}
