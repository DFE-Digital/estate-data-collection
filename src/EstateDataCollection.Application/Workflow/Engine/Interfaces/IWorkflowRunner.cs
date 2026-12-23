using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Workflow.Engine.Interfaces;

public interface IWorkflowRunner : IApplication
{
    IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredEngineDescriptors();

    IReadOnlyList<IWorkflowStep> GetRegisteredSteps()
    {
        return [];
    }

    IReadOnlyList<WorkflowDefinition> GetRegisteredDefinitions()
    {
        return [];
    }

    Task<Result<PayloadValidationReport>> RunAsync(
        WorkflowContext context,
        CancellationToken cancellationToken = default);

    Task<Result<PayloadValidationReport>> RunAsync(
        WorkflowDefinition definition,
        WorkflowContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a pipeline and returns a pipeline-agnostic <see cref="WorkflowExecutionResult"/> carrying
    /// a typed <see cref="IWorkflowInfoState"/> (<see cref="WorkflowCompletedInfo"/>, <see cref="WorkflowFailedInfo"/>,
    /// or <see cref="WorkflowSuspendedInfo"/>) and optional <paramref name="startAtStepId"/> resumption support (ADR 0031).
    /// </summary>
    Task<Result<WorkflowExecutionResult>> ExecuteAsync(
        WorkflowContext context,
        string? startAtStepId = null,
        CancellationToken cancellationToken = default);

    Task<Result<WorkflowExecutionResult>> ExecuteAsync(
        WorkflowDefinition definition,
        WorkflowContext context,
        string? startAtStepId = null,
        CancellationToken cancellationToken = default);
}
