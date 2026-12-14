using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Workflow.Dispatch.Interfaces;

/// <summary>
/// Event-driven entry point for executing <see cref="WorkflowExecutionMode.Direct"/> pipelines inline
/// and dispatching <see cref="WorkflowExecutionMode.Queued"/> pipelines as asynchronous events.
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

    Task<Result<PipelineDispatchReceipt>> DispatchEventAsync(
        IEvent triggerEvent,
        CancellationToken cancellationToken = default);

    Task<Result<PipelineDispatchReceipt>> EnqueueAsync(
        string pipelineName,
        IEvent triggerEvent,
        CancellationToken cancellationToken = default);
}
