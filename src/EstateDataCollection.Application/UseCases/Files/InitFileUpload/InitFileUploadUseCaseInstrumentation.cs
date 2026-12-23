using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Application.UseCases.Files.InitFileUpload;

public sealed partial class InitFileUploadUseCaseInstrumentation(
    ILogger<InitFileUploadUseCase> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Initialising file upload for submission {SubmissionId} (fileName={FileName}, contentType={ContentType}, sizeBytes={SizeBytes})"
    )]
    public partial void InitialisingFileUpload(Guid submissionId, string fileName, string contentType, long sizeBytes);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Initialised file upload {FileId} for submission {SubmissionId} (sanitised={FileName}, expiresAtUtc={ExpiresAtUtc:O})"
    )]
    public partial void FileUploadInitialised(Guid submissionId, Guid fileId, string fileName, DateTimeOffset expiresAtUtc);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "File upload preflight rejected for submission {SubmissionId}: {ErrorCode} - {Reason}"
    )]
    public partial void FileUploadPreflightRejected(Guid submissionId, string errorCode, string reason);
}
