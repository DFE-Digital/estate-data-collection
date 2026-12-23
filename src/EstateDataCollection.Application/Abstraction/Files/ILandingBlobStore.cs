using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Files;

/// <summary>
/// Public-only Landing Storage Account abstraction for ephemeral untrusted uploads and optional
/// quarantine isolation. Never registered with real credentials on <c>AzureFunctions.Admin</c>.
/// </summary>
public interface ILandingBlobStore : IInfrastructure
{
    bool IsQuarantineConfigured { get; }

    string BuildLandingBlobName(Guid submissionId, Guid fileId);

    Task<Result<LandingBlobOpenReadResult>> OpenReadWithETagAsync(
        string landingBlobName,
        string? expectedETag,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Copies a malicious blob server-side into the configured <c>quarantine</c> container
    /// (<c>{orgKey}/{submissionId}/{fileId}</c>). Returns <c>null</c> without error when
    /// <see cref="IsQuarantineConfigured"/> is false.
    /// </summary>
    Task<Result<string?>> CopyToQuarantineAsync(
        string landingBlobName,
        string orgKey,
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> DeleteLandingBlobAsync(
        string landingBlobName,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> LandingBlobExistsAsync(
        string landingBlobName,
        CancellationToken cancellationToken = default);
}
