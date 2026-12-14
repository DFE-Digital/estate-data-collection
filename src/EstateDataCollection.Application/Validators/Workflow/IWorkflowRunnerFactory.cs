using EstateDataCollection.Application.Models;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Validators.Workflow;

/// <summary>
/// Resolves context-specific <see cref="IWorkflowRunner"/> instances and constructs
/// <see cref="WorkflowContext"/> objects populated with typed <see cref="IWorkflowContextItem"/> state.
/// </summary>
public interface IWorkflowRunnerFactory : IApplication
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

    IWorkflowRunner ResolveRunner(WorkflowRunRequest request);

    WorkflowContext CreateContext(WorkflowRunRequest request);

    Task<Result<PayloadValidationReport>> RunAsync(
        WorkflowRunRequest request,
        CancellationToken cancellationToken = default);
}
