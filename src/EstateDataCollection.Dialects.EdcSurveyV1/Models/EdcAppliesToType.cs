namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcAppliesToType(
    string? ListId,
    IReadOnlyList<string> Codes);