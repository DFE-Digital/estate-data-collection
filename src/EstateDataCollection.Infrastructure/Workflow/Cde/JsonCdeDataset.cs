using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Models.Data;

namespace EstateDataCollection.Infrastructure.Workflow.Cde;

/// <summary>
/// Streaming <see cref="ICdeDataset"/> backed by NDJSON/JSONL or a JSON array of row objects.
/// </summary>
internal sealed class JsonCdeDataset : ICdeDataset
{
    private readonly Func<CancellationToken, Task<Stream>> _streamFactory;
    private readonly bool _isNdjson;
    private readonly IReadOnlyDictionary<string, string>? _filters;
    private readonly IReadOnlyDictionary<string, string>? _columnMapping;
    private bool _disposed;

    public JsonCdeDataset(
        Func<CancellationToken, Task<Stream>> streamFactory,
        bool isNdjson,
        IReadOnlyDictionary<string, string>? filters,
        IReadOnlyDictionary<string, string>? columnMapping)
    {
        _streamFactory = streamFactory;
        _isNdjson = isNdjson;
        _filters = filters;
        _columnMapping = columnMapping;
        Columns = columnMapping is { Count: > 0 }
            ? columnMapping.Values.Select(v => new CdeViewColumn(v.Trim())).ToArray()
            : [];
    }

    public IReadOnlyList<CdeViewColumn> Columns { get; private set; }

    public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ReadRowsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await using var stream = await _streamFactory(cancellationToken);

        if (_isNdjson)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: false);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                if (JsonNode.Parse(line) is not JsonObject jsonObj)
                {
                    continue;
                }

                var rawRow = ToDictionary(jsonObj);
                UpdateColumnsIfEmpty(rawRow);
                var mappedRow = CdeRowTransformHelper.ApplyMapping(rawRow, _columnMapping);
                if (CdeRowTransformHelper.MatchesFilters(rawRow, mappedRow, _filters))
                {
                    yield return mappedRow;
                }
            }

            yield break;
        }

        await foreach (var jsonObj in JsonSerializer.DeserializeAsyncEnumerable<JsonObject>(
                           stream,
                           cancellationToken: cancellationToken))
        {
            if (jsonObj is null)
            {
                continue;
            }

            var rawRow = ToDictionary(jsonObj);
            UpdateColumnsIfEmpty(rawRow);
            var mappedRow = CdeRowTransformHelper.ApplyMapping(rawRow, _columnMapping);
            if (CdeRowTransformHelper.MatchesFilters(rawRow, mappedRow, _filters))
            {
                yield return mappedRow;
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
        _disposed = true;
        return ValueTask.CompletedTask;
    }

    private void UpdateColumnsIfEmpty(IReadOnlyDictionary<string, object?> rawRow)
    {
        if (Columns.Count > 0)
        {
            return;
        }

        Columns = rawRow.Keys.Select(k => new CdeViewColumn(k)).ToArray();
    }

    private static IReadOnlyDictionary<string, object?> ToDictionary(JsonObject obj)
    {
        var dict = new Dictionary<string, object?>(obj.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, node) in obj)
        {
            dict[key] = ExtractScalar(node);
        }

        return dict;
    }

    private static object? ExtractScalar(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is JsonValue val)
        {
            if (val.TryGetValue<string>(out var s)) return s;
            if (val.TryGetValue<bool>(out var b)) return b;
            if (val.TryGetValue<long>(out var l)) return l;
            if (val.TryGetValue<decimal>(out var dec)) return dec;
            if (val.TryGetValue<double>(out var d)) return d;
        }

        return node.DeepClone();
    }
}
