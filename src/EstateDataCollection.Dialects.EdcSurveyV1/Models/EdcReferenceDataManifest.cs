namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcReferenceDataManifest(
    string File,
    string? Sha256,
    IReadOnlyList<string> Contains);