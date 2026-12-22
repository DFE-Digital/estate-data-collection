namespace EstateDataCollection.Domain.Submission;

/// <summary>
/// Canonical process step definitions recorded in <see cref="SubmissionAuditEntry.ProcessesConsumed"/>
/// and OpenTelemetry spans/metrics.
/// </summary>
public static class SubmissionProcessCatalog
{
    public static readonly SubmissionProcessDescriptor SchemaResolution =
        new("SchemaResolution", "schema-registry");

    public static readonly SubmissionProcessDescriptor GetSession =
        new("BlobStorage:GetSession", "azure-blob");

    public static readonly SubmissionProcessDescriptor CreateSession =
        new("BlobStorage:CreateSession", "azure-blob");

    public static readonly SubmissionProcessDescriptor GetDraftItems =
        new("BlobStorage:GetDraftItems", "azure-blob");

    public static readonly SubmissionProcessDescriptor GetDraftPayload =
        new("BlobStorage:GetDraftPayload", "azure-blob");

    public static readonly SubmissionProcessDescriptor SaveDraftPayload =
        new("BlobStorage:SaveDraftPayload", "azure-blob");

    public static readonly SubmissionProcessDescriptor PromoteToProcessed =
        new("BlobStorage:PromoteToProcessed", "azure-blob");

    public static readonly SubmissionProcessDescriptor DraftPayloadMerger =
        new("DraftPayloadMerger", "rfc7396-json-merge");

    public static readonly SubmissionProcessDescriptor JsonSchemaValidator =
        new("JsonSchemaValidator", "json-schema");

    public static readonly SubmissionProcessDescriptor QualityRulesValidator =
        new("QualityRulesValidator", "rules-engine");

    public static readonly SubmissionProcessDescriptor IdentifierExtractor =
        new("IdentifierExtractor", "identifier-extractor");

    public static readonly SubmissionProcessDescriptor IdentifierAccessCheck =
        new("IdentifierAccessCheck", "identifier-access-check");

    public static readonly SubmissionProcessDescriptor SecurityGuard =
        new("SecurityGuard", "security-guard");

    public static readonly SubmissionProcessDescriptor CrossSubmissionEnrichment =
        new("CrossSubmissionEnrichment", "cross-submission-enrichment");

    public static readonly SubmissionProcessDescriptor ReferenceDataEnrichment =
        new("ReferenceDataEnrichment", "reference-data-enrichment");

    public static readonly SubmissionProcessDescriptor PayloadEntityEnrichment =
        new("PayloadEntityEnrichment", "payload-entity-enrichment");

    public static readonly SubmissionProcessDescriptor CdeViewEnrichment =
        new("CdeViewEnrichment", "cde-view-enrichment");

    public static readonly SubmissionProcessDescriptor FilePolicyValidation =
        new("FilePolicyValidation", "file-policy-validation");

    public static readonly SubmissionProcessDescriptor FileQuotaCheck =
        new("FileQuotaCheck", "file-quota-check");

    public static readonly SubmissionProcessDescriptor FileAwaitExternalScan =
        new("FileAwaitExternalScan", "file-await-external-scan");

    public static readonly SubmissionProcessDescriptor MintFileUploadSas =
        new("BlobStorage:MintFileUploadSas", "azure-blob-sas");

    public static readonly SubmissionProcessDescriptor SaveFileEnvelope =
        new("BlobStorage:SaveFileEnvelope", "azure-blob");

    public static readonly SubmissionProcessDescriptor GetFileEnvelope =
        new("BlobStorage:GetFileEnvelope", "azure-blob");

    public static readonly SubmissionProcessDescriptor ListFileEnvelopes =
        new("BlobStorage:ListFileEnvelopes", "azure-blob");

    public static readonly SubmissionProcessDescriptor DeleteFileBinary =
        new("BlobStorage:DeleteFileBinary", "azure-blob");

    public static readonly SubmissionProcessDescriptor DownloadFileContent =
        new("BlobStorage:DownloadFileContent", "azure-blob");

    public static readonly SubmissionProcessDescriptor FileReadinessEvaluation =
        new("FileReadinessEvaluation", "file-readiness-evaluator");

    public static readonly SubmissionProcessDescriptor FileStreamIntegrity =
        new("FileStreamIntegrity", "file-stream-integrity");

    public static readonly SubmissionProcessDescriptor FileContentValidation =
        new("FileContentValidation", "file-content-validation");

    public static readonly SubmissionProcessDescriptor FileMetadataInspection =
        new("FileMetadataInspection", "file-metadata-inspection");

    public static readonly SubmissionProcessDescriptor FileMaliciousQuarantine =
        new("FileMaliciousQuarantine", "file-malicious-quarantine");

    public static readonly SubmissionProcessDescriptor FileLandingCleanup =
        new("FileLandingCleanup", "file-landing-cleanup");

    public static readonly SubmissionProcessDescriptor OrgSecurityFlagRecording =
        new("OrgSecurityFlagRecording", "org-security-flag-recording");

    public static readonly SubmissionProcessDescriptor SubmissionFilesEnrichment =
        new("SubmissionFilesEnrichment", "submission-files-enrichment");

    public static readonly SubmissionProcessDescriptor SaveFileContent =
        new("BlobStorage:SaveFileContent", "azure-blob");

    public static readonly SubmissionProcessDescriptor QuarantineFileBinary =
        new("BlobStorage:QuarantineFileBinary", "azure-blob");

    public static readonly SubmissionProcessDescriptor RecordSecurityFlag =
        new("BlobStorage:RecordSecurityFlag", "azure-blob");
}
