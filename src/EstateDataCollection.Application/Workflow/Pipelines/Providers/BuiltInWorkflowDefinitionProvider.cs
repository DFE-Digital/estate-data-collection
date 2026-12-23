using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;

namespace EstateDataCollection.Application.Workflow.Pipelines.Providers;

/// <summary>
/// Builds immutable <see cref="WorkflowDefinition"/> instances once at DI setup time from all
/// registered <see cref="IBuiltInPipeline"/> implementations.
/// </summary>
public sealed class BuiltInWorkflowDefinitionProvider : IWorkflowDefinitionProvider
{
    private readonly IReadOnlyList<WorkflowDefinition> _definitions;

    public BuiltInWorkflowDefinitionProvider(IEnumerable<IBuiltInPipeline> builtInPipelines)
    {
        ArgumentNullException.ThrowIfNull(builtInPipelines);

        _definitions = builtInPipelines
            .Select(pipeline => new WorkflowDefinition(
                Name: pipeline.Name.Trim(),
                Mode: pipeline.Mode,
                Triggers: pipeline.Triggers,
                Steps: pipeline.Steps,
                OperationKind: pipeline.OperationKind,
                ErrorPolicy: pipeline.ErrorPolicy,
                Domain: pipeline.Domain,
                Continuations: pipeline.Continuations))
            .ToArray();
    }

    public IReadOnlyList<WorkflowDefinition> GetDefinitions() => _definitions;
}
