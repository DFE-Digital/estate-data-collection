using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Models.Submissions;

public sealed record SubmissionDraftInventory(
    IReadOnlyList<SubmissionDraftItem> Items,
    int Count,
    DateTimeOffset? LastDraftAtUtc);