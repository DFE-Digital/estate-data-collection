using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Models.Files;

/// <summary>
/// Evaluated readiness of a submission's file attachments, shared by status/check and finalisation flows.
/// </summary>
public sealed record SubmissionFileReadinessReport(
    SubmissionFilesSummaryDto Summary,
    IReadOnlyList<ValidationError> BlockingErrors,
    IReadOnlyList<string> RecommendedNextSteps,
    Error? FinalisationBlockingError);