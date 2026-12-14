using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;

namespace EstateDataCollection.Application.Workflow.Pipelines.Models;

/// <summary>
/// Specifies how a registered workflow pipeline executes when triggered.
/// </summary>
public enum WorkflowExecutionMode
{
    /// <summary>
    /// Executes inline and in-process within the caller's execution context, returning the result directly
    /// to the caller (for example HTTP request/response validation and dry-run schema verification).
    /// </summary>
    Direct = 0,

    /// <summary>
    /// Enqueues a pipeline run message onto <see cref="IPipelineQueue"/> for asynchronous background execution
    /// in its own isolated <see cref="Execution.ExecutionScope"/>, supporting multi-pipeline event fan-out.
    /// </summary>
    Queued = 1
}
