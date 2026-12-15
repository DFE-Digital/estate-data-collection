using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Workflow.Dispatch.Models;

/// <summary>
/// Context-item-driven input envelope for invoking non-payload or general pipelines through
/// <see cref="Interfaces.IPipelineDispatcher"/> without requiring JSON payload strings or a mandatory schema (ADR 0031).
/// </summary>
public sealed record PipelineContextRunInput(
    IReadOnlyList<IWorkflowContextItem>? ContextItems = null,
    ValidationOptions? Options = null,
    Guid? SubmissionId = null,
    Guid? OriginExecutionId = null,
    ContractGroupProfile? GroupProfile = null,
    IReadOnlyDictionary<string, string>? ScopeContext = null,
    string? StartAtStepId = null);
