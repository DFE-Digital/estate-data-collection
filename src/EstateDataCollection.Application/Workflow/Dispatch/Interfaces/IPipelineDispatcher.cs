using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Workflow.Dispatch.Interfaces;

/// <summary>
/// Event-driven entry point for executing <see cref="WorkflowExecutionMode.Direct"/> pipelines inline,
/// resuming suspended pipelines via durable bookmarks, and dispatching <see cref="WorkflowExecutionMode.Queued"/>
/// pipelines as asynchronous events (ADR 0028, ADR 0031).
/// </summary>
public interface IPipelineDispatcher : IApplication
{
    IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredEngineDescriptors();

    IReadOnlyList<IWorkflowStep> GetRegisteredSteps();

    IReadOnlyList<WorkflowDefinition> GetRegisteredDefinitions();

    Task<Result<PayloadValidationReport>> RunDirectAsync(
        string pipelineName,
        PipelineRunInput input,
        CancellationToken cancellationToken = default);

    Task<Result<PayloadValidationReport>> RunDirectForEventAsync(
        IEvent triggerEvent,
        PipelineRunInput input,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a direct pipeline using typed <see cref="IWorkflowContextItem"/> inputs and returns a
    /// pipeline-agnostic <see cref="WorkflowExecutionResult"/> carrying <see cref="IWorkflowInfoState"/> (ADR 0031).
    /// Automatically persists a durable <c>WorkflowSuspensionBookmark</c> when a step suspends.
    /// </summary>
    Task<Result<WorkflowExecutionResult>> RunDirectContextAsync(
        string pipelineName,
        PipelineContextRunInput input,
        CancellationToken cancellationToken = default);

    Task<Result<WorkflowExecutionResult>> RunDirectContextForEventAsync(
        IEvent triggerEvent,
        PipelineContextRunInput input,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resumes a previously suspended pipeline from its persisted <c>WorkflowSuspensionBookmark</c> by rehydrating
    /// fresh domain context via <see cref="IWorkflowContextRehydrator"/> and continuing at <c>ResumeAtStepId</c> (ADR 0031).
    /// </summary>
    Task<Result<WorkflowExecutionResult>> ResumeAsync(
        string pipelineName,
        string correlationKey,
        IEvent? resumeEvent = null,
        CancellationToken cancellationToken = default);

    Task<Result<PipelineDispatchReceipt>> DispatchEventAsync(
        IEvent triggerEvent,
        CancellationToken cancellationToken = default);

    Task<Result<PipelineDispatchReceipt>> EnqueueAsync(
        string pipelineName,
        IEvent triggerEvent,
        CancellationToken cancellationToken = default);
}
