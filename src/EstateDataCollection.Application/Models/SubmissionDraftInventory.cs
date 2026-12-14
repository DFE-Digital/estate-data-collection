using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Models;

public sealed record SubmissionDraftInventory(
    IReadOnlyList<SubmissionDraftItem> Items,
    int Count,
    DateTimeOffset? LastDraftAtUtc);