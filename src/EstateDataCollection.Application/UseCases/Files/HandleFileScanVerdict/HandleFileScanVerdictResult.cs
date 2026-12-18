using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.UseCases.Files.HandleFileScanVerdict;

public sealed record HandleFileScanVerdictResult(
    Guid SubmissionId,
    Guid FileId,
    SubmissionFileStatus? FinalStatus,
    FileScanVerdict Verdict,
    bool WasIdempotentNoOp = false,
    bool IsTransientFailure = false,
    string? Summary = null);
