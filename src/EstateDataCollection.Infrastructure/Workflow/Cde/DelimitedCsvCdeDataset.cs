using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Models.Data;

namespace EstateDataCollection.Infrastructure.Workflow.Cde;

/// <summary>
/// Streaming <see cref="ICdeDataset"/> backed by a CSV stream.
/// Preserves cell values as strings so leading-zero identifiers (such as UK LAESTAB/DfE codes) are never corrupted.
/// </summary>
internal sealed class DelimitedCsvCdeDataset : ICdeDataset
{
    private readonly Func<CancellationToken, Task<Stream>> _streamFactory;
    private readonly IReadOnlyDictionary<string, string>? _filters;
    private readonly IReadOnlyDictionary<string, string>? _columnMapping;
    private readonly IReadOnlyList<string> _sourceHeaders;
    private Stream? _initialStream;
    private StreamReader? _initialReader;
    private bool _initialConsumed;
    private bool _disposed;

    private DelimitedCsvCdeDataset(
        Stream initialStream,
        StreamReader initialReader,
        Func<CancellationToken, Task<Stream>> streamFactory,
        IReadOnlyList<string> sourceHeaders,
        IReadOnlyList<CdeViewColumn> columns,
        IReadOnlyDictionary<string, string>? filters,
        IReadOnlyDictionary<string, string>? columnMapping)
    {
        _initialStream = initialStream;
        _initialReader = initialReader;
        _streamFactory = streamFactory;
        _sourceHeaders = sourceHeaders;
        Columns = columns;
        _filters = filters;
        _columnMapping = columnMapping;
    }

    public IReadOnlyList<CdeViewColumn> Columns { get; }

    public static async Task<DelimitedCsvCdeDataset> CreateAsync(
        Func<CancellationToken, Task<Stream>> streamFactory,
        IReadOnlyDictionary<string, string>? filters,
        IReadOnlyDictionary<string, string>? columnMapping,
        CancellationToken cancellationToken)
    {
        var stream = await streamFactory(cancellationToken);
        var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: false);

        try
        {
            var rawHeaders = await CsvLineParser.ReadRecordAsync(reader, cancellationToken);
            if (rawHeaders is null || rawHeaders.Count == 0)
            {
                return new DelimitedCsvCdeDataset(stream, reader, streamFactory, [], [], filters, columnMapping);
            }

            var sourceHeaders = rawHeaders
                .Select(CsvLineParser.TrimBomAndWhitespace)
                .ToArray();

            var columns = BuildColumns(sourceHeaders, columnMapping);
            return new DelimitedCsvCdeDataset(stream, reader, streamFactory, sourceHeaders, columns, filters, columnMapping);
        }
        catch
        {
            reader.Dispose();
            await stream.DisposeAsync();
            throw;
        }
    }

    public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadRowsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_sourceHeaders.Count == 0)
        {
            yield break;
        }

        StreamReader reader;
        var ownsReader = false;

        if (!_initialConsumed && _initialReader is not null)
        {
            _initialConsumed = true;
            reader = _initialReader;
        }
        else
        {
            var freshStream = await _streamFactory(cancellationToken);
            reader = new StreamReader(freshStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: false);
            ownsReader = true;
            // Skip header record on re-read
            _ = await CsvLineParser.ReadRecordAsync(reader, cancellationToken);
        }

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var record = await CsvLineParser.ReadRecordAsync(reader, cancellationToken);
                if (record is null)
                {
                    break;
                }

                var rawRow = new Dictionary<string, object?>(_sourceHeaders.Count, StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < _sourceHeaders.Count; i++)
                {
                    var header = _sourceHeaders[i];
                    if (string.IsNullOrEmpty(header))
                    {
                        continue;
                    }

                    var rawValue = i < record.Count ? record[i] : string.Empty;
                    rawRow[header] = rawValue;
                }

                var mappedRow = CdeRowTransformHelper.ApplyMapping(rawRow, _columnMapping);
                if (!CdeRowTransformHelper.MatchesFilters(rawRow, mappedRow, _filters))
                {
                    continue;
                }

                yield return mappedRow;
            }
        }
        finally
        {
            if (ownsReader)
            {
                reader.Dispose();
            }
        }
    }

    public async Task<Stream?> OpenRawStreamAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return await _streamFactory(cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _initialReader?.Dispose();
        _initialReader = null;
        _initialStream = null;
        return ValueTask.CompletedTask;
    }

    private static IReadOnlyList<CdeViewColumn> BuildColumns(
        IReadOnlyList<string> sourceHeaders,
        IReadOnlyDictionary<string, string>? columnMapping)
    {
        if (columnMapping is not { Count: > 0 })
        {
            return sourceHeaders
                .Where(h => !string.IsNullOrEmpty(h))
                .Select(h => new CdeViewColumn(h))
                .ToArray();
        }

        var mapped = new List<CdeViewColumn>(columnMapping.Count);
        foreach (var (sourceCol, targetCol) in columnMapping)
        {
            if (sourceHeaders.Contains(sourceCol, StringComparer.OrdinalIgnoreCase))
            {
                mapped.Add(new CdeViewColumn(string.IsNullOrWhiteSpace(targetCol) ? sourceCol : targetCol.Trim()));
            }
        }

        return mapped;
    }
}

internal static class CdeRowTransformHelper
{
    public static IReadOnlyDictionary<string, object?> ApplyMapping(
        IReadOnlyDictionary<string, object?> sourceRow,
        IReadOnlyDictionary<string, string>? columnMapping)
    {
        if (columnMapping is not { Count: > 0 })
        {
            return sourceRow;
        }

        var mapped = new Dictionary<string, object?>(columnMapping.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (sourceCol, targetCol) in columnMapping)
        {
            if (string.IsNullOrWhiteSpace(sourceCol))
            {
                continue;
            }

            var outputName = string.IsNullOrWhiteSpace(targetCol) ? sourceCol.Trim() : targetCol.Trim();
            mapped[outputName] = sourceRow.TryGetValue(sourceCol.Trim(), out var val) ? val : null;
        }

        return mapped;
    }

    public static bool MatchesFilters(
        IReadOnlyDictionary<string, object?> sourceRow,
        IReadOnlyDictionary<string, object?> mappedRow,
        IReadOnlyDictionary<string, string>? filters)
    {
        if (filters is not { Count: > 0 })
        {
            return true;
        }

        foreach (var (column, expected) in filters)
        {
            if (string.IsNullOrWhiteSpace(column))
            {
                continue;
            }

            object? actualValue;
            if (!mappedRow.TryGetValue(column, out actualValue) && !sourceRow.TryGetValue(column, out actualValue))
            {
                return false;
            }

            var actualText = FormatComparable(actualValue);
            if (!string.Equals(actualText, expected, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public static string FormatComparable(object? value)
    {
        return value switch
        {
            null => string.Empty,
            string s => s.Trim(),
            bool b => b ? "true" : "false",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture).Trim(),
            _ => value.ToString()?.Trim() ?? string.Empty
        };
    }
}
