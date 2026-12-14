using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Providers;

namespace EstateDataCollection.Application.Workflow.Dispatch;

/// <summary>
/// Default <see cref="IPipelineRegistry"/> that indexes pipeline definitions by canonical <see cref="WorkflowDefinition.Name"/>
/// and by <see cref="WorkflowTriggerBinding"/> for direct and queued dispatch.
/// </summary>
public sealed class PipelineRegistry : IPipelineRegistry
{
    private readonly Dictionary<string, WorkflowDefinition> _byName;
    private readonly Dictionary<TriggerKey, WorkflowDefinition> _directByTrigger;
    private readonly Dictionary<TriggerKey, List<WorkflowDefinition>> _queuedByTrigger;

    public PipelineRegistry(
        IEnumerable<IWorkflowDefinitionProvider> providers,
        IEnumerable<WorkflowDefinition>? explicitDefinitions = null)
    {
        ArgumentNullException.ThrowIfNull(providers);

        _byName = new Dictionary<string, WorkflowDefinition>(StringComparer.OrdinalIgnoreCase);
        _directByTrigger = new Dictionary<TriggerKey, WorkflowDefinition>(TriggerKeyComparer.Instance);
        _queuedByTrigger = new Dictionary<TriggerKey, List<WorkflowDefinition>>(TriggerKeyComparer.Instance);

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

    public WorkflowDefinition? ResolveDirectForTrigger(WorkflowTriggerBinding trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        if (string.IsNullOrWhiteSpace(trigger.Name))
        {
            return null;
        }

        var key = new TriggerKey(trigger.Kind, trigger.Name.Trim());
        return _directByTrigger.TryGetValue(key, out var def) ? def : null;
    }

    public IReadOnlyList<WorkflowDefinition> ResolveQueuedForTrigger(WorkflowTriggerBinding trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        if (string.IsNullOrWhiteSpace(trigger.Name))
        {
            return [];
        }

        var key = new TriggerKey(trigger.Kind, trigger.Name.Trim());
        return _queuedByTrigger.TryGetValue(key, out var defs) ? defs : [];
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
            if (trigger is null || string.IsNullOrWhiteSpace(trigger.Name))
            {
                continue;
            }

            var key = new TriggerKey(trigger.Kind, trigger.Name.Trim());
            if (normalised.Mode == WorkflowExecutionMode.Direct)
            {
                _directByTrigger[key] = normalised;
            }
            else
            {
                if (!_queuedByTrigger.TryGetValue(key, out var list))
                {
                    list = [];
                    _queuedByTrigger[key] = list;
                }

                list.RemoveAll(existing => string.Equals(existing.Name, normalisedName, StringComparison.OrdinalIgnoreCase));
                list.Add(normalised);
            }
        }
    }

    private readonly record struct TriggerKey(WorkflowTriggerKind Kind, string Name);

    private sealed class TriggerKeyComparer : IEqualityComparer<TriggerKey>
    {
        public static readonly TriggerKeyComparer Instance = new();

        public bool Equals(TriggerKey x, TriggerKey y) =>
            x.Kind == y.Kind &&
            string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(TriggerKey obj) =>
            HashCode.Combine(obj.Kind, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }
}
