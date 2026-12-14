using EstateDataCollection.Application.Models;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Validators.Workflow;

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
}
