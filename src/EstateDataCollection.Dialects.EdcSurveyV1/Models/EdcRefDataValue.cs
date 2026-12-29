namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcRefDataValue(
    string Code,
    string? Label,
    string? Definition,
    int? SortOrder,
    string ParentList,
    string ParentCode,
    bool Active,
    bool? Exclusive);