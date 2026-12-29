namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcCollectionInfo(
    string Id,
    string? Name,
    string? ProformaVersion,
    string? Status,
    string? Frequency,
    IReadOnlyList<string> DataCategories);