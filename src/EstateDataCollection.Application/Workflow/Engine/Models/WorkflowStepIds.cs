using EstateDataCollection.Application.Workflow.Steps;

namespace EstateDataCollection.Application.Workflow.Engine.Models;

public static class WorkflowStepIds
{
    public const string JsonSchema = JsonSchemaWorkflowStep.Address;
    public const string IdentifierExtraction = IdentifierExtractionWorkflowStep.Address;
    public const string IdentifierAccessCheck = IdentifierAccessCheckWorkflowStep.Address;
    public const string PayloadEntityEnrichment = PayloadEntityEnrichmentWorkflowStep.Address;
    public const string CrossSubmissionEnrichment = CrossSubmissionEnrichmentWorkflowStep.Address;
    public const string ReferenceDataEnrichment = ReferenceDataEnrichmentWorkflowStep.Address;
    public const string CdeViewEnrichment = CdeViewEnrichmentWorkflowStep.Address;
    public const string QualityRules = QualityRulesWorkflowStep.Address;
    public const string ContractConsistency = "contract-consistency-analyser";
    public const string FilePolicyValidation = FilePolicyValidationWorkflowStep.Address;
    public const string FileQuotaCheck = FileQuotaCheckWorkflowStep.Address;
    public const string FileAwaitExternalScan = FileAwaitExternalScanWorkflowStep.Address;
    public const string FileStreamIntegrity = FileStreamIntegrityWorkflowStep.Address;
    public const string FileContentValidation = FileContentValidationWorkflowStep.Address;
    public const string FileMetadataInspection = FileMetadataInspectionWorkflowStep.Address;
    public const string FileMaliciousQuarantine = FileMaliciousQuarantineWorkflowStep.Address;
    public const string FileLandingCleanup = FileLandingCleanupWorkflowStep.Address;
    public const string OrgSecurityFlagRecording = OrgSecurityFlagRecordingWorkflowStep.Address;
    public const string SubmissionFilesEnrichment = SubmissionFilesEnrichmentWorkflowStep.Address;
}