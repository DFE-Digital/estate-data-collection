using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Files;

/// <summary>
/// Public-only Landing Storage Account abstraction for ephemeral untrusted uploads and optional
/// quarantine configuration checks. Never registered with real credentials on <c>AzureFunctions.Admin</c>.
/// </summary>
public interface ILandingBlobStore : IInfrastructure
{
    bool IsQuarantineConfigured { get; }

    string BuildLandingBlobName(Guid submissionId, Guid fileId);

    Task<Result<bool>> DeleteLandingBlobAsync(
        string landingBlobName,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> LandingBlobExistsAsync(
        string landingBlobName,
        CancellationToken cancellationToken = default);
}
