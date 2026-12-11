using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Domain.Cde;

namespace EstateDataCollection.Application.Validators.Workflow.ContextItems;

/// <summary>
/// Typed workflow context item holding the metadata and materialised rows for each CDE view
/// loaded during <see cref="Steps.CdeViewEnrichmentWorkflowStep"/>.
/// </summary>
public sealed record CdeViewResultsContextItem(
    IReadOnlyDictionary<string, CdeViewLoadedDataset> Views) : IWorkflowContextItem;

public sealed record CdeViewLoadedDataset(
    string Alias,
    string ViewAddress,
    CdeViewResponseStatus Status,
    IReadOnlyList<CdeViewColumn> Columns,
    int RowCount,
    bool WasTruncated,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows);
