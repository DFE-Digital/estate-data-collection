using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Files;

/// <summary>
/// Pure Null Object implementation of <see cref="ISubmissionFileStore"/> used when <c>Files:Provider</c> is
/// <see cref="FileStorageProviderKind.Null"/> or no concrete storage provider is registered (ADR 0030).
/// Read operations return empty/not-found cleanly; write/content mutations fail closed with HTTP 503.
/// </summary>
public sealed class NullSubmissionFileStore : ISubmissionFileStore
{
    public static readonly NullSubmissionFileStore Instance = new();

    private NullSubmissionFileStore()
    {
    }

    public Task<Result<SubmissionFileRecord>> SaveEnvelopeAsync(
        SubmissionFileEnvelope envelope,
        string? expectedETag = null,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<SubmissionFileRecord>.Failure(
                Error.ServiceUnavailable(
                    ErrorCodes.FileStorageNotConfigured,
                new { Message = "File storage provider is set to Null." })));
    }

    public Task<Result<SubmissionFileRecord?>> GetEnvelopeAsync(
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<SubmissionFileRecord?>.Success(null));
    }

    public Task<Result<IReadOnlyList<SubmissionFileRecord>>> ListEnvelopesAsync(
        Guid submissionId,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<IReadOnlyList<SubmissionFileRecord>>.Success([]));
    }

    public Task<Result<SubmissionFileContentStream>> OpenContentReadAsync(
        Guid submissionId,
        Guid fileId,
        string fileName,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<SubmissionFileContentStream>.Failure(
                Error.ServiceUnavailable(
                    ErrorCodes.FileStorageNotConfigured,
                    new
                    {
                        Message = FileMessages.FileStorageNotConfiguredReason
                    })));
    }

    public Task<Result<string>> SaveContentAsync(
        Guid submissionId,
        Guid fileId,
        Stream contentStream,
        string contentType,
        string sha256,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<string>.Failure(
                Error.ServiceUnavailable(
                    ErrorCodes.FileStorageNotConfigured,
                    new
                    {
                        Message = FileMessages.FileStorageNotConfiguredReason
                    })));
    }

    public Task<Result<bool>> ContentExistsAsync(
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<bool>.Success(false));
    }

    public Task<Result<bool>> DeleteContentAsync(
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<bool>.Success(false));
    }

    public Task<Result<SubmissionFileManifest?>> ReadManifestAsync(
        string processedBundlePrefix,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<SubmissionFileManifest?>.Success(null));
    }
}
