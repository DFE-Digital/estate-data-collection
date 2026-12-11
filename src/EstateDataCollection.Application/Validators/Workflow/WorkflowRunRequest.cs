using System.Text.Json.Nodes;
using EstateDataCollection.Application.Models.Contracts;
using EstateDataCollection.Application.Models.Options;

namespace EstateDataCollection.Application.Validators.Workflow;

/// <summary>
/// Input request passed to <see cref="IWorkflowRunnerFactory"/> to construct a flow-scoped
/// <see cref="WorkflowContext"/> and resolve the matching <see cref="IWorkflowRunner"/>.
/// </summary>
public sealed record WorkflowRunRequest(
    WorkflowOperationKind OperationKind,
    ResolvedSchema Schema,
    string RawPayloadJson,
    ValidationOptions? Options = null,
    Guid? SubmissionId = null,
    IReadOnlyDictionary<string, JsonNode?>? AmbientFixtures = null,
    IReadOnlyList<IWorkflowContextItem>? ContextItems = null,
    string? PipelineKeyOverride = null);
