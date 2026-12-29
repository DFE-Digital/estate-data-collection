namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcLocationLevel(
    string Code,
    string? Name,
    int HierarchyOrder,
    IReadOnlyList<string> ParentLevels,
    IReadOnlyList<string> TypeLists,
    bool MandatoryInHierarchy,
    bool MultiplePerParent,
    bool ElementRequired,
    string Kind,
    bool UsedByCollection);