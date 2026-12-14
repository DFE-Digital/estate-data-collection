using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Infrastructure.Workflow.Pipelines;

/// <summary>
/// Pure Null Object implementation of <see cref="IPipelineQueue"/> used when no concrete
/// asynchronous queue transport (Azure Storage Queue / Service Bus) is configured (ADR 0030).
/// </summary>
public sealed class NullPipelineQueue : IPipelineQueue
{
    public static readonly NullPipelineQueue Instance = new();

    public Task<Result> EnqueueAsync(PipelineRunMessage message, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Result.Success());
    }
}
