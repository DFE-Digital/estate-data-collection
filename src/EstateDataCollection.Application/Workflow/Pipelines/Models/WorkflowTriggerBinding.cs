using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Workflow.Dispatch.Models;

namespace EstateDataCollection.Application.Workflow.Pipelines.Models;

/// <summary>
/// Declares an event trigger subscription on a <see cref="WorkflowDefinition"/> (mirroring future declarative <c>on:</c> bindings).
/// </summary>
public sealed record WorkflowTriggerBinding(string EventName)
{
    public static WorkflowTriggerBinding ForEvent<TEvent>() where TEvent : IEvent
    {
        if (typeof(TEvent) == typeof(PipelineEvent))
        {
            throw new ArgumentException(
                $"Use {nameof(ForEvent)}(string) when binding a dynamic {nameof(PipelineEvent)} trigger.",
                nameof(TEvent));
        }

        return new(typeof(TEvent).Name);
    }

    public static WorkflowTriggerBinding ForEvent(string eventName) =>
        new(eventName);
}