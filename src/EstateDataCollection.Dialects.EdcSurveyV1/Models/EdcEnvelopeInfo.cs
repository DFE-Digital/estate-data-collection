namespace EstateDataCollection.Dialects.EdcSurveyV1.Models;

public sealed record EdcEnvelopeInfo(
    string SchemaId,
    string SchemaVersion,
    IReadOnlyDictionary<string, string?> AnswerValueField,
    string RuleEngine);