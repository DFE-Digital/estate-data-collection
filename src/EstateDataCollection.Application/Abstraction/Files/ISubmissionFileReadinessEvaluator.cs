using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Abstraction.Files;

/// <summary>
/// Shared file readiness evaluator computing <see cref="SubmissionFilesSummaryDto"/>, pending/rejected
/// finalisation blockers, lazy <see cref="SubmissionFileStatus.Expired"/> and <c>isScanStale</c> diagnostics
/// across <c>GET /submissions/{id}</c>, <c>GET /submissions/{id}/check</c>, and <c>POST /finalise</c>.
/// </summary>
public interface ISubmissionFileReadinessEvaluator : IApplication
{
    Task<Result<SubmissionFileReadinessReport>> EvaluateAsync(
        SubmissionSession session,
        SchemaMetadata? schemaMetadata,
        CancellationToken cancellationToken = default);

    SubmissionFileReadinessReport EvaluateEnvelopes(
        Guid submissionId,
        IReadOnlyList<SubmissionFileEnvelope> envelopes,
        SchemaFilePolicy? schemaFilePolicy,
        DateTimeOffset utcNow);

    SubmissionFileReadinessReport EvaluateFinalisedManifest(
        SubmissionFileManifest? manifest,
        SchemaFilePolicy? schemaFilePolicy);
}
