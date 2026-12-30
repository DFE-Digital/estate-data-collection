using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Models.Submissions;

public sealed record SubmissionQueryPageRequest(
    string? SchemaName = null,
    int? SchemaVersion = null,
    SubmissionStatusFilter? Status = null,
    string? SearchQuery = null,
    string? OwnerOrgKey = null,
    int Page = 1,
    int PageSize = 50);

public sealed record SubmissionSummaryPage(
    IReadOnlyList<SubmissionSummary> Items,
    int TotalCount,
    int Page,
    int PageSize,
    bool HasMore);
