using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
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
}
