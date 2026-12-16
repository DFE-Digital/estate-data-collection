using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Application.UseCases.Files.GetSubmissionFile;

public sealed partial class GetSubmissionFileUseCaseInstrumentation(
    ILogger<GetSubmissionFileUseCase> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Fetched file {FileId} for submission {SubmissionId} (status={Status}, notModified={IsNotModified}, staleScan={IsScanStale})"
    )]
    public partial void SubmissionFileFetched(Guid submissionId, Guid fileId, string status, bool isNotModified, bool isScanStale);
}
