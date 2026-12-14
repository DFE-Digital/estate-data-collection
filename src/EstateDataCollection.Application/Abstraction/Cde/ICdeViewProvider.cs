using EstateDataCollection.Application.Models.Data;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Cde;

/// <summary>
/// Medal-agnostic abstraction for reading tabular views from the Common Data Environment (CDE),
/// whether backed by <c>NullCdeViewProvider</c>, static CSV/NDJSON/JSON tables in Blob Storage,
/// or a future Databricks connector.
/// </summary>
public interface ICdeViewProvider : IInfrastructure
{
    /// <summary>
    /// Queries the requested CDE view and returns a disposable <see cref="CdeViewResponse"/>
    /// carrying a streaming <see cref="ICdeDataset"/> when found.
    /// </summary>
    Task<Result<CdeViewResponse>> QueryViewAsync(
        CdeViewQueryRequest request,
        CancellationToken cancellationToken = default);
}
