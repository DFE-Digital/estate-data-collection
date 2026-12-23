using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;

namespace EstateDataCollection.Tests.Unit.TestHelpers;

internal sealed class InMemoryWorkflowDefinitionProvider(
    IEnumerable<WorkflowDefinition> definitions) : IWorkflowDefinitionProvider
{
    private readonly IReadOnlyList<WorkflowDefinition> _definitions = definitions.ToArray();

    public IReadOnlyList<WorkflowDefinition> GetDefinitions() => _definitions;
}
