using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Markers;

namespace EstateDataCollection.Application.Workflow.Dispatch.Interfaces;

/// <summary>
/// Central registry of all workflow pipeline definitions loaded from <see cref="IWorkflowDefinitionProvider"/>s
/// (both built-in <see cref="IBuiltInPipeline"/> definitions and future declarative <c>.yml</c> providers).
/// </summary>
public interface IPipelineRegistry : IApplication
{
    WorkflowDefinition? GetByName(string pipelineName);

    WorkflowDefinition? ResolveDirectForTrigger(WorkflowTriggerBinding trigger);

    IReadOnlyList<WorkflowDefinition> ResolveQueuedForTrigger(WorkflowTriggerBinding trigger);

    IReadOnlyList<WorkflowDefinition> GetAll();
}
