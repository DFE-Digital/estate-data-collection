using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Bookmarks;

/// <summary>
/// Pure Null Object implementation of <see cref="IWorkflowBookmarkStore"/> used when no durable
/// bookmark storage is configured (ADR 0030, ADR 0031).
/// </summary>
public sealed class NullWorkflowBookmarkStore : IWorkflowBookmarkStore
{
    private static readonly IReadOnlyList<WorkflowSuspensionBookmark> EmptyBookmarks = [];

    public static NullWorkflowBookmarkStore Instance { get; } = new();

    public async Task<Result<WorkflowBookmarkRecord>> SaveAsync(
        WorkflowSuspensionBookmark bookmark,
        string? expectedETag = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bookmark);
        return Result<WorkflowBookmarkRecord>.Success(new WorkflowBookmarkRecord(bookmark, null));
    }

    public async Task<Result<WorkflowBookmarkRecord?>> GetAsync(
        string pipelineName,
        string correlationKey,
        CancellationToken cancellationToken = default)
    {
        return Result<WorkflowBookmarkRecord?>.Success(null);
    }

    public async Task<Result<IReadOnlyList<WorkflowSuspensionBookmark>>> ListAsync(
        string? pipelineName = null,
        WorkflowBookmarkStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        return Result<IReadOnlyList<WorkflowSuspensionBookmark>>.Success(EmptyBookmarks);
    }
}
