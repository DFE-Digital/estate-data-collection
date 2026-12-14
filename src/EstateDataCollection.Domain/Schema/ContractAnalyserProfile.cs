namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Per-contract-group severity profile controlling static analysis and verification checks (ADR 0029).
/// </summary>
public sealed class ContractAnalyserProfile
{
    public AnalyserCheckSeverity IdentifierAlignment { get; set; } = AnalyserCheckSeverity.Error;
    public AnalyserCheckSeverity RuleFieldExistence { get; set; } = AnalyserCheckSeverity.Error;
    public AnalyserCheckSeverity RuleFieldCasing { get; set; } = AnalyserCheckSeverity.Error;
    public AnalyserCheckSeverity RuleTargetPaths { get; set; } = AnalyserCheckSeverity.Error;
    public AnalyserCheckSeverity RuleDependencies { get; set; } = AnalyserCheckSeverity.Error;
    public AnalyserCheckSeverity EnumLiterals { get; set; } = AnalyserCheckSeverity.Error;
    public AnalyserCheckSeverity ThresholdInversions { get; set; } = AnalyserCheckSeverity.Warning;
    public AnalyserCheckSeverity RequiredVsOptionalConflicts { get; set; } = AnalyserCheckSeverity.Warning;
    public AnalyserCheckSeverity DisabledStepAmbientReferences { get; set; } = AnalyserCheckSeverity.Warning;

    public static ContractAnalyserProfile CreateSubmissionDefault() => new()
    {
        IdentifierAlignment = AnalyserCheckSeverity.Error,
        RuleFieldExistence = AnalyserCheckSeverity.Error,
        RuleFieldCasing = AnalyserCheckSeverity.Error,
        RuleTargetPaths = AnalyserCheckSeverity.Error,
        RuleDependencies = AnalyserCheckSeverity.Error,
        EnumLiterals = AnalyserCheckSeverity.Error,
        ThresholdInversions = AnalyserCheckSeverity.Warning,
        RequiredVsOptionalConflicts = AnalyserCheckSeverity.Warning,
        DisabledStepAmbientReferences = AnalyserCheckSeverity.Warning
    };

    public static ContractAnalyserProfile CreateInternalContractDefault() => new()
    {
        IdentifierAlignment = AnalyserCheckSeverity.Off,
        RuleFieldExistence = AnalyserCheckSeverity.Error,
        RuleFieldCasing = AnalyserCheckSeverity.Error,
        RuleTargetPaths = AnalyserCheckSeverity.Error,
        RuleDependencies = AnalyserCheckSeverity.Error,
        EnumLiterals = AnalyserCheckSeverity.Error,
        ThresholdInversions = AnalyserCheckSeverity.Warning,
        RequiredVsOptionalConflicts = AnalyserCheckSeverity.Warning,
        DisabledStepAmbientReferences = AnalyserCheckSeverity.Warning
    };
}
