namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcSection(
    string Id,
    string? DataCategory,
    string? Name,
    string? DefaultTargetLevel,
    IReadOnlyList<string> TargetLevels,
    int DisplayOrder);