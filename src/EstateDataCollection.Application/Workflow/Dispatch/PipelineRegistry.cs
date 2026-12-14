using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Providers;

namespace EstateDataCollection.Application.Workflow.Dispatch;

/// <summary>
/// Default <see cref="IPipelineRegistry"/> that indexes pipeline definitions by canonical <see cref="WorkflowDefinition.Name"/>
/// and by event name (<see cref="WorkflowTriggerBinding.EventName"/>) for direct and queued dispatch.
/// </summary>
public sealed class PipelineRegistry : IPipelineRegistry
{
    private readonly Dictionary<string, WorkflowDefinition> _byName;
    private readonly Dictionary<string, WorkflowDefinition> _directByEvent;
    private readonly Dictionary<string, List<WorkflowDefinition>> _queuedByEvent;

    public PipelineRegistry(
        IEnumerable<IWorkflowDefinitionProvider> providers,
        IEnumerable<WorkflowDefinition>? explicitDefinitions = null)
    {
        ArgumentNullException.ThrowIfNull(providers);

        _byName = new Dictionary<string, WorkflowDefinition>(StringComparer.OrdinalIgnoreCase);
        _directByEvent = new Dictionary<string, WorkflowDefinition>(StringComparer.OrdinalIgnoreCase);
        _queuedByEvent = new Dictionary<string, List<WorkflowDefinition>>(StringComparer.OrdinalIgnoreCase);

        foreach (var provider in providers)
        {
            if (provider is null)
            {
                continue;
            }

            foreach (var definition in provider.GetDefinitions())
            {
                Register(definition);
            }
        }

        if (explicitDefinitions is not null)
        {
            foreach (var definition in explicitDefinitions)
            {
                Register(definition);
            }
        }
    }

    public static PipelineRegistry CreateDefault(IEnumerable<WorkflowDefinition>? additionalDefinitions = null)
    {
        var provider = new BuiltInWorkflowDefinitionProvider(
        [
            new SubmissionDraftPipeline(),
            new SubmissionStatusPipeline(),
            new SubmissionFinalisePipeline(),
            new SchemaVerifyPipeline()
        ]);

        return new PipelineRegistry([provider], additionalDefinitions);
    }

    public WorkflowDefinition? GetByName(string pipelineName)
    {
        if (string.IsNullOrWhiteSpace(pipelineName))
        {
            return null;
        }

        return _byName.TryGetValue(pipelineName.Trim(), out var def) ? def : null;
    }

    public WorkflowDefinition? ResolveDirectForEvent(string eventName)
    {
        if (string.IsNullOrWhiteSpace(eventName))
        {
            return null;
        }

        return _directByEvent.TryGetValue(eventName.Trim(), out var def) ? def : null;
    }

    public IReadOnlyList<WorkflowDefinition> ResolveQueuedForEvent(string eventName)
    {
        if (string.IsNullOrWhiteSpace(eventName))
        {
            return [];
        }

        return _queuedByEvent.TryGetValue(eventName.Trim(), out var defs) ? defs : [];
    }

    public IReadOnlyList<WorkflowDefinition> GetAll()
    {
        return _byName.Values
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private void Register(WorkflowDefinition definition)
    {
        if (definition is null || string.IsNullOrWhiteSpace(definition.Name))
        {
            return;
        }

        var normalisedName = definition.Name.Trim();
        var normalised = definition with { Name = normalisedName };
        _byName[normalisedName] = normalised;

        if (normalised.Triggers is not { Count: > 0 })
        {
            return;
        }

        foreach (var trigger in normalised.Triggers)
        {
            if (trigger is null || string.IsNullOrWhiteSpace(trigger.EventName))
            {
                continue;
            }

            var eventKey = trigger.EventName.Trim();
            if (normalised.Mode == WorkflowExecutionMode.Direct)
            {
                _directByEvent[eventKey] = normalised;
            }
            else
            {
                if (!_queuedByEvent.TryGetValue(eventKey, out var list))
                {
                    list = [];
                    _queuedByEvent[eventKey] = list;
                }

                list.RemoveAll(existing => string.Equals(existing.Name, normalisedName, StringComparison.OrdinalIgnoreCase));
                list.Add(normalised);
            }
        }
    }
}
