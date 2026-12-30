namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcRefDataList(
    string Id,
    string? Name,
    string? Category,
    string? ValuesIn,
    int ValueCount,
    IReadOnlyList<EdcRefDataValue> Values);