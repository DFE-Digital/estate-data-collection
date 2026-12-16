using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Application.UseCases.Files.ListSubmissionFiles;

public sealed partial class ListSubmissionFilesUseCaseInstrumentation(
    ILogger<ListSubmissionFilesUseCase> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Listed {Count} file(s) for submission {SubmissionId} (finalised={IsFinalised}, notModified={IsNotModified})"
    )]
    public partial void SubmissionFilesListed(Guid submissionId, int count, bool isFinalised, bool isNotModified);
}
