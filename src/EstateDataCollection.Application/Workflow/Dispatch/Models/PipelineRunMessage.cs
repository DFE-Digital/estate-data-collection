using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;

namespace EstateDataCollection.Application.Workflow.Dispatch.Models;

/// <summary>
/// Transport-agnostic queue message emitted by <see cref="IPipelineDispatcher"/> for asynchronous
/// <see cref="WorkflowExecutionMode.Queued"/> pipeline execution.
/// </summary>
public sealed record PipelineRunMessage(
    Guid ExecutionId,
    Guid OriginExecutionId,
    string PipelineName,
    string TriggerName,
    string? PayloadJson = null,
    Guid? SubmissionId = null,
    IReadOnlyDictionary<string, string>? ScopeContext = null,
    string? ActorDisplay = null,
    string? ParentTraceParent = null,
    int DispatchDepth = 0);