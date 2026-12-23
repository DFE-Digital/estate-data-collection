using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.UseCases.Submissions.GetSubmissions;

public sealed record GetSubmissionsRequest(
    string? SchemaName = null,
    int? SchemaVersion = null,
    SubmissionStatusFilter? Status = null,
    string? Query = null,
    string? OwnerOrgKey = null);
