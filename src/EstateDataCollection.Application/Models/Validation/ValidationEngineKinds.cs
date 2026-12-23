namespace EstateDataCollection.Application.Models.Validation;

public static class ValidationEngineKinds
{
    public const string StructuralSchema = "structural-schema";
    public const string QualityRule = "quality-rule";
    public const string IdentifierExtraction = "identifier-extraction";
    public const string ContextEnrichment = "context-enrichment";
    public const string ContractConsistency = "contract-consistency";
    public const string FilePolicy = "file-policy";
    public const string FileIngestion = "file-ingestion";
    public const string FileValidator = "file-validator";
    public const string FileInspector = "file-inspector";
    public const string FileTriage = "file-triage";
    public const string SecurityGuard = "security-guard";
}
