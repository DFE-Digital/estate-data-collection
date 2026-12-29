using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Dialects.EdcSurveyV1;

/// <summary>
/// Check keys emitted by <see cref="EdcSurveyEnvelopeV1Dialect"/> during pre-promotion analysis,
/// overridable via <see cref="ContractAnalyserProfile.CheckSeverities"/>.
/// </summary>
public static class EdcAnalyserCheckKeys
{
    public const string CodePatternMismatch = "edc_code_pattern_mismatch";
    public const string CelCompile = "edc_cel_compile";
    public const string UntranslatedCel = "edc_untranslated_cel";
    public const string DanglingContractRef = "edc_dangling_contract_ref";
    public const string EmptyCatalogueConflict = "edc_empty_catalogue_conflict";
    public const string MandatoryRuleConflict = "edc_mandatory_rule_conflict";
    public const string FormatRuleMismatch = "edc_format_rule_mismatch";
    public const string MultiAnswerSingularRule = "edc_multianswer_singular_rule";
    public const string MissingExclusiveMetadata = "edc_missing_exclusive_metadata";
    public const string ReferenceDataIntegrity = "edc_reference_data_integrity";
    public const string SchemaEnvelopeDrift = "edc_schema_envelope_drift";
}