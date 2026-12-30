using EstateDataCollection.Application.Models.Submissions;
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

    async Task<Result<SubmissionSummaryPage>> ListSubmissionsPageAsync(
        SubmissionQueryPageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 500);

        var allResult = await ListSubmissionsAsync(
            request.SchemaName,
            request.SchemaVersion,
            request.Status,
            request.SearchQuery,
            cancellationToken,
            request.OwnerOrgKey);

        if (allResult.IsFailure)
        {
            return allResult.Error;
        }

        var all = allResult.Value;
        var skip = (page - 1) * pageSize;
        var items = skip < all.Count
            ? all.Skip(skip).Take(pageSize).ToArray()
            : Array.Empty<SubmissionSummary>();

        return new SubmissionSummaryPage(
            Items: items,
            TotalCount: all.Count,
            Page: page,
            PageSize: pageSize,
            HasMore: skip + items.Length < all.Count);
    }

    Task<Result<SubmissionProcessedArtifact?>> GetProcessedArtefactAsync(
        SubmissionSession session,
        CancellationToken cancellationToken = default);
}
