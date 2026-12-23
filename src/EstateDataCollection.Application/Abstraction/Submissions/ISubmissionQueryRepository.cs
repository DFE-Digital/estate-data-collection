using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Abstraction.Submissions;

public interface ISubmissionQueryRepository : IInfrastructure
{
    Task<Result<IReadOnlyList<SubmissionSummary>>> ListSubmissionsAsync(
        string? schemaName = null,
        int? schemaVersion = null,
        SubmissionStatusFilter? status = null,
        string? searchQuery = null,
        CancellationToken cancellationToken = default,
        string? ownerOrgKey = null);

    Task<Result<SubmissionProcessedArtifact?>> GetProcessedArtefactAsync(
        SubmissionSession session,
        CancellationToken cancellationToken = default);
}
