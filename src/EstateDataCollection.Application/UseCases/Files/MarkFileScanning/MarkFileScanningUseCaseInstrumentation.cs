using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Application.UseCases.Files.MarkFileScanning;

public sealed partial class MarkFileScanningUseCaseInstrumentation(
    ILogger<MarkFileScanningUseCase> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Transitioned file {FileId} for submission {SubmissionId} from AwaitingUpload to Scanning."
    )]
    public partial void MarkedScanning(Guid submissionId, Guid fileId);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "SECURITY: Deleted rogue landing blob {BlobName} for terminal/unknown file {FileId} in submission {SubmissionId} (status={Status})."
    )]
    public partial void DeletedRogueLandingBlob(Guid submissionId, Guid fileId, string blobName, string status);
}
