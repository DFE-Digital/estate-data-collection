namespace EstateDataCollection.Domain.Workflow;

/// <summary>
/// Categorises registered validation and analysis engines surfaced in the workflow catalog (ADR 0024, ADR 0028).
/// </summary>
public enum WorkflowEngineCategory
{
    WorkflowStep,
    QualityRuleEngine,
    ContractAnalyser,
    FileValidator,
    FileInspector
}
