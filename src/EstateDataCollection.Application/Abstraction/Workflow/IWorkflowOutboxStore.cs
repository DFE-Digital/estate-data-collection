using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Abstraction.Workflow;

public sealed record WorkflowOutboxRecord(WorkflowOutboxEntry Entry, string? ETag);

/// <summary>
/// Durable outbox store guaranteeing at-least-once replay of post-finalisation events and asynchronous
/// identifier-index projections (ADR 0036).
/// </summary>
public interface IWorkflowOutboxStore : IInfrastructure
{
    Task<Result<WorkflowOutboxEntry>> EnqueueAsync(
        WorkflowOutboxEntry entry,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<WorkflowOutboxRecord>>> ListPendingAsync(
        DateTimeOffset asOfUtc,
        int maxItems = 100,
        CancellationToken cancellationToken = default);

    Task<Result<WorkflowOutboxRecord>> UpdateAsync(
        WorkflowOutboxEntry entry,
        string? expectedETag,
        CancellationToken cancellationToken = default);
}

public sealed class NullWorkflowOutboxStore : IWorkflowOutboxStore
{
    public static NullWorkflowOutboxStore Instance { get; } = new();

    public Task<Result<WorkflowOutboxEntry>> EnqueueAsync(WorkflowOutboxEntry entry, CancellationToken cancellationToken = default)
        => Task.FromResult(Result<WorkflowOutboxEntry>.Success(entry));

    public Task<Result<IReadOnlyList<WorkflowOutboxRecord>>> ListPendingAsync(
        DateTimeOffset asOfUtc,
        int maxItems = 100,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Result<IReadOnlyList<WorkflowOutboxRecord>>.Success(Array.Empty<WorkflowOutboxRecord>()));

    public Task<Result<WorkflowOutboxRecord>> UpdateAsync(
        WorkflowOutboxEntry entry,
        string? expectedETag,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Result<WorkflowOutboxRecord>.Success(new WorkflowOutboxRecord(entry, expectedETag)));
}
