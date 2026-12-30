using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;

namespace EstateDataCollection.Application.Workflow.ContextItems;

/// <summary>
/// Holds the raw JSON submission payload and lazily caches a single parsed <see cref="JsonDocument"/> and
/// read-only <see cref="JsonNode"/> across workflow steps (JSON Schema, Payload Entity Enrichment, CDE Enrichment,
/// and Quality Rules) so multi-MB payloads are never reparsed redundantly in one pipeline execution.
/// </summary>
public sealed record PayloadContextItem(string RawPayloadJson) : IWorkflowContextItem, IDisposable
{
    private JsonDocument? _cachedDocument;
    private bool _documentAttempted;
    private JsonException? _documentError;

    private JsonNode? _cachedNode;
    private bool _nodeAttempted;
    private JsonException? _nodeError;

    private bool _disposed;

    public bool TryGetOrParseDocument(out JsonDocument? document, out JsonException? parseError)
    {
        if (!_documentAttempted)
        {
            _documentAttempted = true;
            if (!string.IsNullOrWhiteSpace(RawPayloadJson))
            {
                try
                {
                    _cachedDocument = JsonDocument.Parse(RawPayloadJson);
                }
                catch (JsonException ex)
                {
                    _documentError = ex;
                }
            }
        }

        document = _cachedDocument;
        parseError = _documentError;
        return document is not null && parseError is null;
    }

    public bool TryGetOrParseNode(out JsonNode? node, out JsonException? parseError)
    {
        if (!_nodeAttempted)
        {
            _nodeAttempted = true;
            if (!string.IsNullOrWhiteSpace(RawPayloadJson))
            {
                try
                {
                    _cachedNode = JsonNode.Parse(RawPayloadJson);
                }
                catch (JsonException ex)
                {
                    _nodeError = ex;
                }
            }
        }

        node = _cachedNode;
        parseError = _nodeError;
        return node is not null && parseError is null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cachedDocument?.Dispose();
        _cachedDocument = null;
        _cachedNode = null;
    }
}
