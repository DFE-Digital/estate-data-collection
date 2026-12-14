using EstateDataCollection.Application.Models.Data;

namespace EstateDataCollection.Application.Abstraction.Cde;

/// <summary>
/// Streaming tabular dataset returned by an <see cref="ICdeViewProvider"/>.
/// Implementations yield rows lazily to support both large export/read endpoints and capped rule enrichment
/// without buffering entire tables into JSON DOM trees.
/// </summary>
public interface ICdeDataset : IAsyncDisposable
{
    /// <summary>
    /// Column schema of the dataset (post column-mapping when a mapping was supplied).
    /// </summary>
    IReadOnlyList<CdeViewColumn> Columns { get; }

    /// <summary>
    /// Lazily streams mapped and filtered rows from the underlying view or file.
    /// </summary>
    IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadRowsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Optionally opens the underlying raw data stream (e.g. CSV/NDJSON/Arrow stream) for pass-through streaming endpoints.
    /// Returns <c>null</c> when the provider does not expose a raw byte stream.
    /// </summary>
    Task<Stream?> OpenRawStreamAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult<Stream?>(null);
    }
}
