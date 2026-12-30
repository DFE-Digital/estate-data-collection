using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Specialized;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Persistence;

/// <summary>
/// Azure Blob Lease implementation of <see cref="ISubmissionLeaseProvider"/>.
/// Acquires an exclusive blob lease on <c>{submissionId}/session.json</c> with bounded contention retries
/// to prevent TOCTOU races across concurrent file-upload quota checks and mutations.
/// </summary>
public sealed class BlobSubmissionLeaseProvider(
    BlobServiceClient blobServiceClient,
    IOptions<BlobSubmissionRepositoryOptions> options
) : ISubmissionLeaseProvider
{
    private const int MaxAcquireAttempts = 4;

    public async Task<Result<IAsyncDisposable?>> TryAcquireLeaseAsync(
        Guid submissionId,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        var clampedSeconds = Math.Clamp((int)Math.Ceiling(duration.TotalSeconds), 15, 60);
        var leaseDuration = TimeSpan.FromSeconds(clampedSeconds);

        var container = blobServiceClient.GetBlobContainerClient(options.Value.PayloadContainerName);
        var blobName = options.Value.SessionBlobNameFormat.FormatWith(new { submissionId });
        var sessionBlob = container.GetBlobClient(blobName);
        var leaseClient = sessionBlob.GetBlobLeaseClient();

        for (var attempt = 0; attempt < MaxAcquireAttempts; attempt++)
        {
            try
            {
                await leaseClient.AcquireAsync(leaseDuration, cancellationToken: cancellationToken);
                return Result<IAsyncDisposable?>.Success(new BlobLeaseHandle(leaseClient));
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Let downstream session lookup produce the standard 404 Submission.NotFound response.
                return Result<IAsyncDisposable?>.Success(null);
            }
            catch (RequestFailedException ex) when (ex.Status == 409)
            {
                if (attempt < MaxAcquireAttempts - 1)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(50 * (attempt + 1)), cancellationToken);
                    continue;
                }

                return Error.Conflict(
                    ErrorCodes.SubmissionLeaseConflict,
                    new { Message = $"Another concurrent operation holds an exclusive lock on submission '{submissionId}'. Please retry." });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Error.Failure(ErrorCodes.StorageReadFailed, new { ex.Message });
            }
        }

        return Error.Conflict(
            ErrorCodes.SubmissionLeaseConflict,
            new { Message = $"Another concurrent operation holds an exclusive lock on submission '{submissionId}'. Please retry." });
    }

    private sealed class BlobLeaseHandle(BlobLeaseClient leaseClient) : IAsyncDisposable
    {
        private int _disposed;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                await leaseClient.ReleaseAsync(cancellationToken: CancellationToken.None);
            }
            catch
            {
                // Best-effort lease release; Azure automatically expires leases after 15-60s.
            }
        }
    }
}
