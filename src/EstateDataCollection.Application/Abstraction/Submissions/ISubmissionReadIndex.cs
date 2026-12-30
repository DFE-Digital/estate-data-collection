using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Abstraction.Submissions;

/// <summary>
/// Optional secondary read projection (e.g. Azure Table Storage or indexed store) enabling O(log N)
/// paginated submission listing without full Blob container scans.
/// When <see cref="IsEnabled"/> is <c>false</c> (<see cref="NullSubmissionReadIndex"/>), queries fall back
/// to metadata-accelerated Blob Storage listing.
/// </summary>
public interface ISubmissionReadIndex : IInfrastructure
{
    bool IsEnabled { get; }

    Task<Result> UpsertAsync(SubmissionSummary summary, CancellationToken cancellationToken = default);

    Task<Result<SubmissionSummaryPage>> QueryPageAsync(
        SubmissionQueryPageRequest request,
        CancellationToken cancellationToken = default);
}

public sealed class NullSubmissionReadIndex : ISubmissionReadIndex
{
    public static NullSubmissionReadIndex Instance { get; } = new();

    public bool IsEnabled => false;

    public Task<Result> UpsertAsync(SubmissionSummary summary, CancellationToken cancellationToken = default)
        => Task.FromResult(Result.Success());

    public Task<Result<SubmissionSummaryPage>> QueryPageAsync(
        SubmissionQueryPageRequest request,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Result<SubmissionSummaryPage>.Success(
            new SubmissionSummaryPage([], 0, Math.Max(1, request.Page), Math.Clamp(request.PageSize, 1, 500), false)));
}
