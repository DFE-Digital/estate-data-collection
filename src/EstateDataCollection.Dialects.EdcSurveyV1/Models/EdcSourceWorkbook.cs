namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcSourceWorkbook(
    string? File,
    string? Version,
    string? Sha256);