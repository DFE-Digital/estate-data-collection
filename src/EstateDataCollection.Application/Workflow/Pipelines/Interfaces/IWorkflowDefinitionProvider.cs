using EstateDataCollection.Application.Workflow.Dispatch;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;

namespace EstateDataCollection.Application.Workflow.Pipelines.Interfaces;

/// <summary>
/// Supplies registered <see cref="WorkflowDefinition"/> instances to <see cref="IPipelineRegistry"/>.
/// Built-in pipelines are composed from DI-discovered <see cref="IBuiltInPipeline"/> classes;
/// future declarative <c>.yml</c> workflow providers implement this same interface.
/// </summary>
public interface IWorkflowDefinitionProvider
{
    IReadOnlyList<WorkflowDefinition> GetDefinitions();
}
