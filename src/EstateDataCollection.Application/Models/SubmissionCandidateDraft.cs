namespace EstateDataCollection.Application.Models;

public sealed record SubmissionCandidateDraft(
    string MergedPayloadJson,
    int DraftCountAfterSave);