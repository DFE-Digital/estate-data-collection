using EstateDataCollection.Application.Workflow.Steps;

namespace EstateDataCollection.Application.Workflow.Engine.Models;

public static class WorkflowStepIds
{
    public const string JsonSchema = JsonSchemaWorkflowStep.Address;
    public const string IdentifierExtraction = IdentifierExtractionWorkflowStep.Address;
    public const string PayloadEntityEnrichment = PayloadEntityEnrichmentWorkflowStep.Address;
    public const string CrossSubmissionEnrichment = CrossSubmissionEnrichmentWorkflowStep.Address;
    public const string ReferenceDataEnrichment = ReferenceDataEnrichmentWorkflowStep.Address;
    public const string CdeViewEnrichment = CdeViewEnrichmentWorkflowStep.Address;
    public const string QualityRules = QualityRulesWorkflowStep.Address;
    public const string ContractConsistency = "contract-consistency-analyser";
    public const string FilePolicyValidation = FilePolicyValidationWorkflowStep.Address;
    public const string FileQuotaCheck = FileQuotaCheckWorkflowStep.Address;
    public const string FileAwaitExternalScan = FileAwaitExternalScanWorkflowStep.Address;
}