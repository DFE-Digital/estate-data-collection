namespace EstateDataCollection.Application.Models.Validation;

public sealed record BatchRuleViolation(
    string TargetPath,
    string? Message = null);