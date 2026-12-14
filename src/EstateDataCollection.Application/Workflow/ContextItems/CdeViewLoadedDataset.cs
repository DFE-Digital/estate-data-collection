using EstateDataCollection.Application.Models.Cde;
using EstateDataCollection.Domain.Cde;

namespace EstateDataCollection.Application.Workflow.ContextItems;

public sealed record CdeViewLoadedDataset(
    string Alias,
    string ViewAddress,
    CdeViewResponseStatus Status,
    IReadOnlyList<CdeViewColumn> Columns,
    int RowCount,
    bool WasTruncated,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows);