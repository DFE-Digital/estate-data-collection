namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcPreSurveyInfo(
    string? Selection,
    int Questions,
    int DistinctQuestionIds,
    IReadOnlyList<EdcPreSurveyExcludedRule> ExcludedRuleAssignments);