using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Files;

/// <summary>
/// Pure Null Object implementation of <see cref="ISasTokenGenerator"/> (ADR 0030).
/// Fails closed with HTTP 503 (<see cref="ErrorCodes.FileStorageNotConfigured"/>) whenever upload SAS minting is attempted
/// without a configured Landing Storage provider.
/// </summary>
public sealed class NullSasTokenGenerator : ISasTokenGenerator
{
    public static readonly NullSasTokenGenerator Instance = new();

    private NullSasTokenGenerator()
    {
    }

    public Task<Result<SasUploadToken>> GenerateUploadSasAsync(
        Guid submissionId,
        Guid fileId,
        string landingBlobName,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Result<SasUploadToken>.Failure(
            Error.ServiceUnavailable(
                ErrorCodes.FileStorageNotConfigured,
                new { Message = FileMessages.FileStorageNotConfiguredReason })));
    }
}
