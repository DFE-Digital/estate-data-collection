using EstateDataCollection.Application.Workflow.Engine.Interfaces;

namespace EstateDataCollection.Application.Workflow.ContextItems;

/// <summary>
/// Null Object <see cref="IWorkflowContextItem"/> attached to a <see cref="Engine.Contexts.WorkflowContext"/>
/// when no explicit pipeline name was supplied. Downstream consumers requiring registry lookup fail
/// deterministically rather than guessing a default pipeline, while explicit-definition runs and
/// standalone step executions continue cleanly.
/// </summary>
public sealed record NullPipelineContextItem : IWorkflowContextItem
{
    public static NullPipelineContextItem Instance { get; } = new();

    private NullPipelineContextItem()
    {
    }
}
