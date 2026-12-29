using System.Text.Json.Nodes;

namespace EstateDataCollection.Application.Abstraction.Dialects.Contexts;

/// <summary>
/// Context handed to <see cref="Capabilities.IDialectEntityExtractor.ExtractPayloadEntities"/>
/// during <c>PayloadEntityEnrichmentWorkflowStep</c>.
/// </summary>
public sealed class PayloadEntityExtractionContext(
    JsonObject rootObject,
    Action<string?> addSiteId,
    Action<string?> addBlockId,
    Action<string?> addEvidenceId)
{
    public JsonObject RootObject { get; } = rootObject;

    public void AddSiteId(string? id) => addSiteId(id);

    public void AddBlockId(string? id) => addBlockId(id);

    public void AddEvidenceId(string? id) => addEvidenceId(id);
}
