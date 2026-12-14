using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Security;

namespace EstateDataCollection.Application.Execution;

/// <summary>
/// Scrutor decorator over <see cref="IUseCase{TResult, TRequest}"/> that establishes an ambient
/// <see cref="ExecutionScope"/> (OpenTelemetry spans/metrics, actor attribution, step tracing)
/// for <see cref="IAuditedSubmissionRequest"/> and <see cref="ITracedExecutionRequest"/> operations,
/// delegating durable audit persistence to matching <see cref="IExecutionAuditSink"/> implementations.
/// Non-traced use cases pass through without overhead.
/// </summary>
public sealed class ExecutionScopeDecorator<TResult, TRequest>(
    IUseCase<TResult, TRequest> inner,
    IEnumerable<IExecutionAuditSink>? auditSinks = null,
    ISubmissionAuditStore? auditStore = null,
    ProcessExecutionInstrumentation? processInstrumentation = null,
    IActorContext? actorContext = null
) : IUseCase<TResult, TRequest>
{
    private readonly IReadOnlyList<IExecutionAuditSink> _sinks = ResolveSinks(auditSinks, auditStore);

    public async Task<Result<TResult>> ExecuteAsync(
        TRequest request,
        CancellationToken cancellationToken = default)
    {
        string actionName;
        Guid initialSubmissionId;
        ExecutionTriggerKind triggerKind;
        IReadOnlyDictionary<string, string>? initialContext;

        if (request is IAuditedSubmissionRequest auditedRequest)
        {
            actionName = auditedRequest.AuditActionName;
            initialSubmissionId = auditedRequest.InitialSubmissionId;
            triggerKind = ExecutionTriggerKind.HttpEndpoint;
            initialContext = null;
        }
        else if (request is ITracedExecutionRequest tracedRequest)
        {
            actionName = tracedRequest.ExecutionActionName;
            initialSubmissionId = Guid.Empty;
            triggerKind = tracedRequest.TriggerKind;
            initialContext = tracedRequest.InitialExecutionContext;
        }
        else
        {
            return await inner.ExecuteAsync(request, cancellationToken);
        }

        using var scope = ExecutionScope.Start(
            action: actionName,
            submissionId: initialSubmissionId,
            instrumentation: processInstrumentation,
            auditStore: auditStore,
            actorContext: actorContext,
            triggerKind: triggerKind,
            context: initialContext);

        var result = await inner.ExecuteAsync(request, cancellationToken);

        var handledBySink = false;
        foreach (var sink in _sinks)
        {
            if (!sink.CanHandle(scope))
            {
                continue;
            }

            handledBySink = true;
            if (result.IsSuccess)
            {
                await sink.RecordSuccessAsync(scope, cancellationToken);
            }
            else
            {
                await sink.RecordFailureAsync(scope, result.Error, cancellationToken);
            }
        }

        if (!handledBySink && result.IsFailure)
        {
            scope.MarkRootFailed(result.Error);
        }

        return result;
    }

    private static IReadOnlyList<IExecutionAuditSink> ResolveSinks(
        IEnumerable<IExecutionAuditSink>? auditSinks,
        ISubmissionAuditStore? auditStore)
    {
        var registered = auditSinks?.ToArray() ?? [];
        if (registered.Length > 0)
        {
            return registered;
        }

        return auditStore is not null
            ? [new SubmissionExecutionAuditSink(auditStore)]
            : [];
    }
}
