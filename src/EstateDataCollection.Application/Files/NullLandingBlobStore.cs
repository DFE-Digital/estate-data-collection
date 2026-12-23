using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Files;

/// <summary>
/// Pure Null Object implementation of <see cref="ILandingBlobStore"/> (ADR 0030).
/// Used on <c>AzureFunctions.Admin</c> (which never accesses Landing Storage) and when <c>Files:Provider</c> is <c>Null</c>.
/// </summary>
public sealed class NullLandingBlobStore : ILandingBlobStore
{
    public static readonly NullLandingBlobStore Instance = new();

    private NullLandingBlobStore()
    {
    }

    public bool IsQuarantineConfigured => false;

    public string BuildLandingBlobName(Guid submissionId, Guid fileId) => $"{submissionId}/{fileId}";

    public Task<Result<LandingBlobOpenReadResult>> OpenReadWithETagAsync(
        string landingBlobName,
        string? expectedETag,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<LandingBlobOpenReadResult>.Success(
                new LandingBlobOpenReadResult(Content: null, ContentLength: 0, ETag: null, IsNotFound: true)));
    }

    public Task<Result<string?>> CopyToQuarantineAsync(
        string landingBlobName,
        string orgKey,
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<string?>.Success(null));
    }

    public Task<Result<bool>> DeleteLandingBlobAsync(
        string landingBlobName,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<bool>.Success(false));
    }

    public Task<Result<bool>> LandingBlobExistsAsync(
        string landingBlobName,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<bool>.Success(false));
    }
}
