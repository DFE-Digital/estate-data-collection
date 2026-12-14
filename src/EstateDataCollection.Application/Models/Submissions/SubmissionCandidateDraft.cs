namespace EstateDataCollection.Application.Models.Submissions;

public sealed record SubmissionCandidateDraft(
    string MergedPayloadJson,
    int DraftCountAfterSave);