using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;

namespace EstateDataCollection.Application.Workflow.Dispatch.Models;

/// <summary>
/// Confirmation returned by <see cref="IPipelineDispatcher.DispatchEventAsync"/> or
/// <see cref="IPipelineDispatcher.EnqueueAsync"/> recording which queued pipelines were scheduled.
/// </summary>
public sealed record PipelineDispatchReceipt(
    Guid OriginExecutionId,
    string TriggerName,
    IReadOnlyList<string> EnqueuedPipelines);