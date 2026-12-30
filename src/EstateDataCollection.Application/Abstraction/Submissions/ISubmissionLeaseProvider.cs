using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Submissions;

/// <summary>
/// Acquires short-lived exclusive per-submission leases to serialise concurrent state mutations
/// (such as parallel file-upload quota reservation and submission finalisation).
/// </summary>
public interface ISubmissionLeaseProvider : IInfrastructure
{
    Task<Result<IAsyncDisposable?>> TryAcquireLeaseAsync(
        Guid submissionId,
        TimeSpan duration,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// No-op fallback <see cref="ISubmissionLeaseProvider"/> for environments or unit tests without Blob Storage.
/// </summary>
public sealed class NullSubmissionLeaseProvider : ISubmissionLeaseProvider
{
    public static NullSubmissionLeaseProvider Instance { get; } = new();

    public Task<Result<IAsyncDisposable?>> TryAcquireLeaseAsync(
        Guid submissionId,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Result<IAsyncDisposable?>.Success(null));
    }
}
