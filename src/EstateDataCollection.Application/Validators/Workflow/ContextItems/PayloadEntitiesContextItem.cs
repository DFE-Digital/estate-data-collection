namespace EstateDataCollection.Application.Validators.Workflow.ContextItems;

/// <summary>
/// Typed workflow context item carrying payload-wide estate entity identifiers extracted by
/// <see cref="Steps.PayloadEntityEnrichmentWorkflowStep"/>.
/// </summary>
public sealed record PayloadEntitiesContextItem(
    IReadOnlyList<string> ValidSiteIds,
    IReadOnlyList<string> ValidBlockIds,
    IReadOnlyList<string> ValidEvidenceIds) : IWorkflowContextItem;
