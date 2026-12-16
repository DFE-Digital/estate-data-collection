using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Application.UseCases.Files.DownloadSubmissionFileContent;

public sealed partial class DownloadSubmissionFileContentUseCaseInstrumentation(
    ILogger<DownloadSubmissionFileContentUseCase> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Streaming clean content for file {FileId} on submission {SubmissionId} ({FileName}, {ContentLength} bytes)"
    )]
    public partial void StreamingFileContent(Guid submissionId, Guid fileId, string fileName, long contentLength);
}
