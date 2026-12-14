using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Models.Cde;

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
    private bool _initialStreamConsumed;
    private bool _disposed;

    private DelimitedCsvCdeDataset(
        Stream? initialStream,
        StreamReader? initialReader,
        Func<CancellationToken, Task<Stream>> streamFactory,
        IReadOnlyList<string> sourceHeaders,
        IReadOnlyList<CdeViewColumn> columns,
        IReadOnlyDictionary<string, string>? filters,
        IReadOnlyDictionary<string, string>? columnMapping)
    {
        _initialStream = initialStream;
        _initialReader = initialReader;
        _initialStreamConsumed = initialStream is null || initialReader is null;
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
        StreamReader? reader = null;

        try
        {
            reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);

            var rawHeaders = await CsvLineParser.ReadRecordAsync(reader, cancellationToken);
            if (rawHeaders is null || rawHeaders.Count == 0)
            {
                reader.Dispose();
                await stream.DisposeAsync();
                return new DelimitedCsvCdeDataset(null, null, streamFactory, [], [], filters, columnMapping);
            }

            var sourceHeaders = rawHeaders
                .Select(CsvLineParser.TrimBomAndWhitespace)
                .ToArray();

            var columns = CdeRowTransformHelper.BuildColumns(sourceHeaders, columnMapping);
            return new DelimitedCsvCdeDataset(stream, reader, streamFactory, sourceHeaders, columns, filters, columnMapping);
        }
        catch
        {
            reader?.Dispose();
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

        Stream stream;
        StreamReader? reader = null;
        var isReEnumeration = false;

        if (!_initialStreamConsumed && _initialReader is not null && _initialStream is not null)
        {
            _initialStreamConsumed = true;
            stream = _initialStream;
            reader = _initialReader;
            _initialReader = null;
            _initialStream = null;
        }
        else
        {
            isReEnumeration = true;
            stream = await _streamFactory(cancellationToken);
        }

        try
        {
            if (isReEnumeration)
            {
                reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                // Skip header record on re-read
                _ = await CsvLineParser.ReadRecordAsync(reader, cancellationToken);
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var record = await CsvLineParser.ReadRecordAsync(reader!, cancellationToken);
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
            reader?.Dispose();
            await stream.DisposeAsync();
        }
    }

    public async Task<Stream?> OpenRawStreamAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return await _streamFactory(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var reader = _initialReader;
        var stream = _initialStream;
        _initialReader = null;
        _initialStream = null;

        reader?.Dispose();
        if (stream is not null)
        {
            await stream.DisposeAsync();
        }
    }
}

internal static class CdeRowTransformHelper
{
    public static IReadOnlyList<CdeViewColumn> BuildColumns(
        IReadOnlyList<string>? sourceHeaders,
        IReadOnlyDictionary<string, string>? columnMapping)
    {
        if (columnMapping is { Count: > 0 })
        {
            var mapped = new List<CdeViewColumn>(columnMapping.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (sourceCol, targetCol) in columnMapping)
            {
                if (string.IsNullOrWhiteSpace(sourceCol))
                {
                    continue;
                }

                var outputName = string.IsNullOrWhiteSpace(targetCol)
                    ? sourceCol.Trim()
                    : targetCol.Trim();

                if (seen.Add(outputName))
                {
                    mapped.Add(new CdeViewColumn(outputName));
                }
            }

            return mapped;
        }

        if (sourceHeaders is not { Count: > 0 })
        {
            return [];
        }

        var unmapped = new List<CdeViewColumn>(sourceHeaders.Count);
        var seenHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawHeader in sourceHeaders)
        {
            if (string.IsNullOrWhiteSpace(rawHeader))
            {
                continue;
            }

            var header = rawHeader.Trim();
            if (seenHeaders.Add(header))
            {
                unmapped.Add(new CdeViewColumn(header));
            }
        }

        return unmapped;
    }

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

            if (expected is null)
            {
                return false;
            }

            var trimmedColumn = column.Trim();
            object? actualValue;
            if (!mappedRow.TryGetValue(trimmedColumn, out actualValue) && !sourceRow.TryGetValue(trimmedColumn, out actualValue))
            {
                return false;
            }

            var actualText = FormatComparable(actualValue);
            if (!string.Equals(actualText, expected.Trim(), StringComparison.OrdinalIgnoreCase))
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
