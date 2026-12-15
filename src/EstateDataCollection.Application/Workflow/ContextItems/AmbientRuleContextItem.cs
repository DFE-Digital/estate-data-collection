using System.Text.Json.Nodes;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;

namespace EstateDataCollection.Application.Workflow.ContextItems;

/// <summary>
/// Typed workflow context item carrying ambient quality-rule variables and dry-run verification fixtures (ADR 0031).
/// </summary>
public sealed class AmbientRuleContextItem(
    Dictionary<string, JsonNode?>? ambientContext = null,
    IReadOnlyDictionary<string, JsonNode?>? ambientFixtures = null
) : IWorkflowContextItem
{
    public Dictionary<string, JsonNode?> AmbientContext { get; } =
        ambientContext ?? new Dictionary<string, JsonNode?>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, JsonNode?>? AmbientFixtures { get; } = ambientFixtures;
}
