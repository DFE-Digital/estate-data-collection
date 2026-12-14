using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;

namespace EstateDataCollection.Application.Workflow.ContextItems;

/// <summary>
/// Typed workflow context item carrying payload-wide estate entity identifiers extracted by
/// <see cref="Steps.PayloadEntityEnrichmentWorkflowStep"/>.
/// </summary>
public sealed record PayloadEntitiesContextItem(
    IReadOnlyList<string> ValidSiteIds,
    IReadOnlyList<string> ValidBlockIds,
    IReadOnlyList<string> ValidEvidenceIds) : IWorkflowContextItem;
