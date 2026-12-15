using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Abstraction.Workflow;

/// <summary>
/// Persisted <see cref="WorkflowSuspensionBookmark"/> paired with its storage concurrency ETag (ADR 0031).
/// </summary>
public sealed record WorkflowBookmarkRecord(
    WorkflowSuspensionBookmark Bookmark,
    string? ETag);

/// <summary>
/// Lightweight durable store for <see cref="WorkflowSuspensionBookmark"/> routing and support-forensics records (ADR 0031).
/// Implementations use optimistic concurrency (<c>IfNoneMatch = *</c> on creation, <c>IfMatch = ETag</c> on transition)
/// and retain completed/timed-out/cancelled bookmarks via storage lifecycle retention for operational diagnostics.
/// </summary>
public interface IWorkflowBookmarkStore : IInfrastructure
{
    Task<Result<WorkflowBookmarkRecord>> SaveAsync(
        WorkflowSuspensionBookmark bookmark,
        string? expectedETag = null,
        CancellationToken cancellationToken = default);

    Task<Result<WorkflowBookmarkRecord?>> GetAsync(
        string pipelineName,
        string correlationKey,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<WorkflowSuspensionBookmark>>> ListAsync(
        string? pipelineName = null,
        WorkflowBookmarkStatus? status = null,
        CancellationToken cancellationToken = default);
}
