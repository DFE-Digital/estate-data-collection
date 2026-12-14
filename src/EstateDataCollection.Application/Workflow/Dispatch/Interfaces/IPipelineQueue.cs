using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Workflow.Dispatch.Interfaces;

/// <summary>
/// Abstraction for enqueueing asynchronous <see cref="WorkflowExecutionMode.Queued"/> pipeline runs.
/// Backed by <c>NullPipelineQueue</c> when no concrete queue transport (e.g. Azure Storage Queue or Service Bus)
/// is registered (ADR 0030).
/// </summary>
public interface IPipelineQueue : IInfrastructure
{
    Task<Result> EnqueueAsync(PipelineRunMessage message, CancellationToken cancellationToken = default);
}
