namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcRuleEngineInfo(
    string Engine,
    string? Language,
    string? Semantics,
    IReadOnlyDictionary<string, string> Variables,
    IReadOnlyDictionary<string, string> Functions);