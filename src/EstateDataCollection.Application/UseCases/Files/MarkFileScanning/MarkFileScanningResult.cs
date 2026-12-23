using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.UseCases.Files.MarkFileScanning;

public sealed record MarkFileScanningResult(
    Guid SubmissionId,
    Guid FileId,
    SubmissionFileStatus? ResultingStatus,
    bool TransitionedToScanning,
    bool RogueBlobDeleted);
