using System.Text.Json.Nodes;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Workflow.Dispatch.Models;

/// <summary>
/// Input envelope supplied when invoking or enqueueing a workflow pipeline via <see cref="IPipelineDispatcher"/>.
/// </summary>
public sealed record PipelineRunInput(
    ResolvedSchema Schema,
    string RawPayloadJson,
    ValidationOptions? Options = null,
    Guid? SubmissionId = null,
    IReadOnlyDictionary<string, JsonNode?>? AmbientFixtures = null,
    IReadOnlyList<IWorkflowContextItem>? ContextItems = null,
    ContractGroupProfile? GroupProfile = null,
    IReadOnlyDictionary<string, string>? ScopeContext = null);