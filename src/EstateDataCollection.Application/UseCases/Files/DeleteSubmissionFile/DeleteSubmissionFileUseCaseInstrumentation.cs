using EstateDataCollection.Common.Markers;
using Microsoft.Extensions.Logging;

namespace EstateDataCollection.Application.UseCases.Files.DeleteSubmissionFile;

public sealed partial class DeleteSubmissionFileUseCaseInstrumentation(
    ILogger<DeleteSubmissionFileUseCase> logger
) : IInstrumentation
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Deleted file {FileId} on draft submission {SubmissionId} (binaryDeleted={BinaryDeleted}, previousStatus={PreviousStatus})"
    )]
    public partial void SubmissionFileDeleted(Guid submissionId, Guid fileId, bool binaryDeleted, string previousStatus);
}
