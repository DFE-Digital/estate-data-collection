using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Application.UseCases.Files.HandleFileScanVerdict;

public sealed partial class HandleFileScanVerdictUseCaseInstrumentation(
    ILogger<HandleFileScanVerdictUseCase> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Processing Defender scan verdict {Verdict} for file {FileId} in submission {SubmissionId} (correlation={DefenderCorrelationId})"
    )]
    public partial void ProcessingVerdict(Guid submissionId, Guid fileId, string verdict, string? defenderCorrelationId);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "File {FileId} for submission {SubmissionId} completed clean triage -> Ready ({SizeBytes} bytes, contentType={ContentType}, sha256={Sha256})"
    )]
    public partial void FileReady(Guid submissionId, Guid fileId, long sizeBytes, string contentType, string sha256);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "SECURITY: File {FileId} for submission {SubmissionId} marked {Status} (verdict={Verdict}, reason={Reason})"
    )]
    public partial void FileRejected(Guid submissionId, Guid fileId, string status, string verdict, string reason);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Transient infrastructure failure during triage of file {FileId} in submission {SubmissionId}: {Error}"
    )]
    public partial void TransientTriageFailure(Guid submissionId, Guid fileId, string error);
}
