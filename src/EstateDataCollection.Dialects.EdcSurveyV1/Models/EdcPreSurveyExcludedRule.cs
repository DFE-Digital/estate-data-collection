namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcPreSurveyExcludedRule(
    string AssignmentId,
    string QuestionId,
    string RuleId,
    string? Reason);