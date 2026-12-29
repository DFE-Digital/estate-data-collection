namespace EstateDataCollection.Tests.Common.Builders.Contracts;

/// <summary>
/// Plain in-memory specification for an ODCS v3.2.0 EDC Survey Envelope v1.1.0 contract
/// and its optional companion <see cref="EdcReferenceDataSpec"/>.
/// Kept intentionally decoupled from production ODCS models so negative tests can express
/// invalid states (e.g. optional questions with leaked VR-MAND rules, mismatched valueField,
/// tampered SHA-256 digests, or extra custom properties).
/// </summary>
public sealed class OdcsContractSpec
{
    public string ApiVersion { get; set; } = "v3.2.0";
    public string Kind { get; set; } = "DataContract";
    public string Id { get; set; } = EdcSurveyV1ContractBuilder.DefaultContractId;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = EdcSurveyV1ContractBuilder.DefaultContractVersion;
    public string Tenant { get; set; } = "DfE";
    public string Domain { get; set; } = "education-estates";
    public string? ContractCreatedTs { get; set; }

    public SourceWorkbookSpec? SourceWorkbook { get; set; }
    public CollectionSpec Collection { get; set; } = new();
    public PreSurveySpec? PreSurvey { get; set; }
    public EnvelopeSpec Envelope { get; set; } = new();
    public ReferenceDataLinkSpec? ReferenceDataLink { get; set; }
    public EdcReferenceDataSpec? ReferenceData { get; set; }
    public string RootLevel { get; set; } = "ESTABLISHMENT";
    public List<string>? EvidenceTags { get; set; }
    public List<LocationLevelSpec> LocationLevels { get; set; } = [];
    public List<SectionSpec> Sections { get; set; } = [];
    public List<RefDataListSpec> RefDataLists { get; set; } = [];
    public List<QuestionSpec> Questions { get; set; } = [];
    public FilePolicySpec? FilePolicy { get; set; }

    /// <summary>
    /// Escape hatch for ad-hoc or intentionally malformed <c>customProperties</c> entries.
    /// </summary>
    public List<(string Property, object? Value)> ExtraCustomProperties { get; } = [];
}

public sealed class SourceWorkbookSpec
{
    public string File { get; set; } = string.Empty;
    public string Version { get; set; } = "2.0";
    public string Sha256 { get; set; } = string.Empty;
}

public sealed class CollectionSpec
{
    public string Id { get; set; } = EdcSurveyV1ContractBuilder.DefaultCollectionId;
    public string Name { get; set; } = string.Empty;
    public string ProformaVersion { get; set; } = "2.0";
    public string Status { get; set; } = "IN_REVIEW";
    public string Frequency { get; set; } = "ROLLING_5YR";
    public List<string>? DataCategories { get; set; }
}

public sealed class PreSurveySpec
{
    public string DerivedFrom { get; set; } = EdcSurveyV1ContractBuilder.DefaultContractId;
    public List<PreSurveyExcludedRuleSpec> ExcludedRules { get; set; } = [];
}

public sealed class PreSurveyExcludedRuleSpec
{
    public string RuleId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public sealed class EnvelopeSpec
{
    public string SchemaId { get; set; } = "urn:dfe:edc:submission-schema:1.1.0";
    public string SchemaVersion { get; set; } = EdcSurveyV1ContractBuilder.DefaultEnvelopeSchemaVersion;
    public Dictionary<string, string?> AnswerValueField { get; set; } = new(StringComparer.Ordinal);
    public string RuleEngine { get; set; } = "cel";
}

public sealed class ReferenceDataLinkSpec
{
    public string File { get; set; } = "nonccd.reference-data.yaml";
    public string? Sha256Override { get; set; }
    public List<string> Contains { get; set; } = ["elementCatalogue"];
}

public sealed class EdcReferenceDataSpec
{
    public string Kind { get; set; } = "EdcReferenceData";
    public string ContractId { get; set; } = EdcSurveyV1ContractBuilder.DefaultContractId;
    public string ContractVersion { get; set; } = EdcSurveyV1ContractBuilder.DefaultContractVersion;
    public string CollectionId { get; set; } = EdcSurveyV1ContractBuilder.DefaultCollectionId;
    public SourceWorkbookSpec? SourceWorkbook { get; set; }
    public ElementCatalogueSpec ElementCatalogue { get; set; } = new();
    public List<RefDataListSpec> RefDataLists { get; set; } = [];
}

public sealed class ElementCatalogueSpec
{
    public List<ElementSchemeSpec> Schemes { get; set; } = [];
    public List<ElementCatalogueEntrySpec> Elements { get; set; } = [];
}

public sealed class ElementSchemeSpec
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public sealed class ElementCatalogueEntrySpec
{
    public string Code { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Scheme { get; set; }
    public string? Parent { get; set; }
    public bool InScope { get; set; } = true;
}

public sealed class LocationLevelSpec
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int HierarchyOrder { get; set; }
    public List<string>? ParentLevels { get; set; }
    public List<string>? TypeLists { get; set; }
    public bool MandatoryInHierarchy { get; set; }
    public bool MultiplePerParent { get; set; }
    public bool ElementRequired { get; set; }
    public string Kind { get; set; } = "physical";
    public bool UsedByCollection { get; set; } = true;
}

public sealed class SectionSpec
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = "CONTEXTUAL";
    public string TargetLevel { get; set; } = "ESTABLISHMENT";
    public int DisplayOrder { get; set; }
}

public sealed class RefDataListSpec
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Kind { get; set; } = "ANSWER";
    public List<RefDataValueSpec> Values { get; set; } = [];
}

public sealed class RefDataValueSpec
{
    public string Code { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public bool Active { get; set; } = true;
    public bool? Exclusive { get; set; }
    public string? ParentCode { get; set; }
}

public sealed class QuestionSpec
{
    public string Id { get; set; } = string.Empty;
    public string QuestionId { get; set; } = string.Empty;
    public string SectionId { get; set; } = "NC-01";
    public int DisplayOrder { get; set; }
    public string FieldRef { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string AnswerType { get; set; } = "TEXT";
    public string? ValueField { get; set; } = "valueText";
    public string? AnswerListId { get; set; }
    public string? Format { get; set; }
    public bool? AllowMultiple { get; set; }
    public string TargetLevel { get; set; } = "ESTABLISHMENT";
    public string Mandatory { get; set; } = "N";
    public string? ConditionCel { get; set; }
    public List<QuestionRuleSpec>? Validation { get; set; }
}

public sealed class QuestionRuleSpec
{
    public string Id { get; set; } = string.Empty;
    public string RuleId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string RuleType { get; set; } = "FORMAT";
    public string Trigger { get; set; } = "ON_SUBMIT";
    public string Severity { get; set; } = "ERROR";
    public string Cel { get; set; } = "true";
    public Dictionary<string, string>? Parameters { get; set; }
    public string Message { get; set; } = string.Empty;
    public bool Active { get; set; } = true;
}

public sealed class FilePolicySpec
{
    public bool Enabled { get; set; }
}
