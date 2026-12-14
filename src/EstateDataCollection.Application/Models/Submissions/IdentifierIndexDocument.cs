namespace EstateDataCollection.Application.Models.Submissions;

public sealed record IdentifierIndexDocument(
    string IdentifierType,
    string IdentifierValue,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<IdentifierIndexEntry> Submissions);