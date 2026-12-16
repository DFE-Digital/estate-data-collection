using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Infrastructure.Persistence.Files;

public sealed partial class SasTokenGeneratorInstrumentation(
    ILogger<SasTokenGeneratorInstrumentation> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Refreshed Entra User Delegation Key for Landing Storage account {AccountName} (expires {ExpiresOnUtc:O}, cache TTL {CacheMinutes}m)"
    )]
    public partial void UserDelegationKeyRefreshed(string accountName, DateTimeOffset expiresOnUtc, int cacheMinutes);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Minted {GeneratorKind} upload SAS for submission {SubmissionId} file {FileId} expiring at {ExpiresAtUtc:O}"
    )]
    public partial void UploadSasMinted(string generatorKind, Guid submissionId, Guid fileId, DateTimeOffset expiresAtUtc);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Failed to mint {GeneratorKind} upload SAS for submission {SubmissionId} file {FileId}: {Error}"
    )]
    public partial void UploadSasMintFailed(string generatorKind, Guid submissionId, Guid fileId, string error);
}
