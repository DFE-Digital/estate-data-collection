namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcQuestionValidationRule(
    string Id,
    string RuleId,
    string? Name,
    string RuleType,
    string Trigger,
    string Severity,
    string? Cel,
    string? CelIssue,
    string? SourceExpression,
    string Message,
    string? AppliesInSection,
    bool OverrideAllowed,
    bool Active,
    IReadOnlyDictionary<string, string> Parameters);