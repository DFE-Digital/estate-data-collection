using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Files;

/// <summary>
/// Mints short-lived, single-blob <c>Create | Write</c> SAS upload tokens targeting Landing Storage.
/// Production uses Entra ID User Delegation SAS; local Development/Testing may use Azurite Shared Key SAS.
/// </summary>
public interface ISasTokenGenerator : IInfrastructure
{
    Task<Result<SasUploadToken>> GenerateUploadSasAsync(
        Guid submissionId,
        Guid fileId,
        string landingBlobName,
        CancellationToken cancellationToken = default);
}
