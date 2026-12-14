namespace EstateDataCollection.Application.Execution;

/// <summary>
/// Optional marker contract for non-submission use-case requests that opt into ambient
/// <see cref="ExecutionScope"/> tracing, OpenTelemetry spans, and run-specific context propagation.
/// </summary>
public interface ITracedExecutionRequest
{
    /// <summary>
    /// Canonical action name recorded on the root <see cref="ExecutionScope"/> span and logs.
    /// </summary>
    string ExecutionActionName { get; }

    /// <summary>
    /// Category of trigger initiating this request.
    /// </summary>
    ExecutionTriggerKind TriggerKind => ExecutionTriggerKind.HttpEndpoint;

    /// <summary>
    /// Optional initial key/value context metadata stamped onto the <see cref="ExecutionScope"/>.
    /// </summary>
    IReadOnlyDictionary<string, string>? InitialExecutionContext => null;
}
