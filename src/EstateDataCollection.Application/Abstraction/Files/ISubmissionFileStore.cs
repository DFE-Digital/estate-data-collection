using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Abstraction.Files;

/// <summary>
/// Core Storage abstraction for permanent <see cref="SubmissionFileEnvelope"/> metadata records,
/// verified clean draft binaries, and finalised <c>manifest.json</c> documents (ADR 0023, ADR 0033).
/// </summary>
public interface ISubmissionFileStore : IInfrastructure
{
    /// <summary>
    /// Creates or updates a permanent file envelope. When <paramref name="expectedETag"/> is null,
    /// enforces <c>IfNoneMatch = *</c> to prevent duplicate creation; otherwise enforces <c>IfMatch = expectedETag</c>.
    /// Stamps <c>file_status</c> and <c>file_size_bytes</c> blob metadata on every write.
    /// </summary>
    Task<Result<SubmissionFileRecord>> SaveEnvelopeAsync(
        SubmissionFileEnvelope envelope,
        string? expectedETag = null,
        CancellationToken cancellationToken = default);

    Task<Result<SubmissionFileRecord?>> GetEnvelopeAsync(
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<SubmissionFileRecord>>> ListEnvelopesAsync(
        Guid submissionId,
        CancellationToken cancellationToken = default);

    Task<Result<SubmissionFileContentStream>> OpenContentReadAsync(
        Guid submissionId,
        Guid fileId,
        string fileName,
        string contentType,
        CancellationToken cancellationToken = default);

    Task<Result<string>> SaveContentAsync(
        Guid submissionId,
        Guid fileId,
        Stream contentStream,
        string contentType,
        string sha256,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> ContentExistsAsync(
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> DeleteContentAsync(
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken = default);

    Task<Result<SubmissionFileManifest?>> ReadManifestAsync(
        string processedBundlePrefix,
        CancellationToken cancellationToken = default);
}
