using EstateDataCollection.Common;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.UseCases.Submissions.GetSubmissions;

public sealed record GetSubmissionsResult(
    IReadOnlyList<SubmissionSummary> Submissions,
    IReadOnlyList<string> AvailableSchemaNames,
    string? SchemaName,
    int? SchemaVersion,
    Node<SubmissionStatusFilter>? Status,
    string? Query,
    string? OwnerOrgKey = null,
    IReadOnlyList<string>? AvailableOrgKeys = null);
