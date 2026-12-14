using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;

namespace EstateDataCollection.Application.Workflow.ContextItems;

/// <summary>
/// Typed workflow context item holding the metadata and materialised rows for each CDE view
/// loaded during <see cref="Steps.CdeViewEnrichmentWorkflowStep"/>.
/// </summary>
public sealed record CdeViewResultsContextItem(
    IReadOnlyDictionary<string, CdeViewLoadedDataset> Views) : IWorkflowContextItem;