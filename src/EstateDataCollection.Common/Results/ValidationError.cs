namespace EstateDataCollection.Common.Results;

/// <summary>
/// Individual field-level or rule-level validation error produced during draft or finalise validation.
/// </summary>
/// <param name="PropertyPath">JSON Pointer or property path identifying the failing field (e.g. `/school/urn`).</param>
/// <param name="Message">Human-readable explanation of the validation failure.</param>
/// <param name="RuleId">Optional rule identifier when the failure originated from a business/quality rule.</param>
/// <param name="Severity">Severity level of the validation issue.</param>
/// <param name="Action">Optional advisory or workflow action associated with the rule.</param>
/// <param name="EngineId">Optional identifier of the validation engine that produced the issue.</param>
public sealed record ValidationError(
    string PropertyPath,
    string Message,
    string? RuleId = null,
    RuleSeverity Severity = RuleSeverity.Error,
    string? Action = null,
    string? EngineId = null);
