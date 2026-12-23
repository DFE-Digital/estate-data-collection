using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Engine.Resolvers;

/// <summary>
/// Validates structural and governance invariants across registered <see cref="WorkflowDefinition"/> pipelines
/// and <see cref="IWorkflowStep"/> implementations (ADR 0032).
/// </summary>
public static class WorkflowDefinitionIntegrityValidator
{
    public static IReadOnlyList<string> Validate(
        IEnumerable<WorkflowDefinition> definitions,
        IEnumerable<IWorkflowStep> steps)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(steps);

        var stepsById = new Dictionary<string, IWorkflowStep>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in steps)
        {
            if (step is not null && !string.IsNullOrWhiteSpace(step.StepId))
            {
                stepsById[step.StepId.Trim()] = step;
            }
        }

        var violations = new List<string>();
        var directEventOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var definition in definitions)
        {
            if (definition is null || string.IsNullOrWhiteSpace(definition.Name))
            {
                continue;
            }

            if (definition.Mode == WorkflowExecutionMode.Direct && definition.Triggers is { Count: > 0 })
            {
                foreach (var trigger in definition.Triggers)
                {
                    if (trigger is null || string.IsNullOrWhiteSpace(trigger.EventName))
                    {
                        continue;
                    }

                    var eventKey = trigger.EventName.Trim();
                    if (directEventOwners.TryGetValue(eventKey, out var existingOwner) &&
                        !string.Equals(existingOwner, definition.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        violations.Add(
                            $"Direct trigger event '{eventKey}' is bound to multiple pipelines ('{existingOwner}' and '{definition.Name}').");
                    }
                    else
                    {
                        directEventOwners[eventKey] = definition.Name;
                    }
                }
            }

            if (definition.Steps is not { Count: > 0 })
            {
                continue;
            }

            foreach (var binding in definition.Steps)
            {
                if (binding is null || string.IsNullOrWhiteSpace(binding.StepId))
                {
                    continue;
                }

                if (!stepsById.TryGetValue(binding.StepId.Trim(), out var step))
                {
                    continue;
                }

                if (step.GovernanceTier == WorkflowStepGovernanceTier.SecurityInvariant &&
                    (!binding.Enabled || !binding.Required))
                {
                    violations.Add(
                        $"Pipeline '{definition.Name}' binds SecurityInvariant step '{step.StepId}' with Enabled={binding.Enabled}, Required={binding.Required}; SecurityInvariant steps must be Enabled=true and Required=true.");
                }

                if (definition.OperationKind.HasValue &&
                    step.SupportedOperations is { Count: > 0 } supportedOps &&
                    !supportedOps.Contains(definition.OperationKind.Value))
                {
                    violations.Add(
                        $"Pipeline '{definition.Name}' (OperationKind={definition.OperationKind.Value}) binds step '{step.StepId}' which does not support that operation.");
                }
            }
        }

        return violations;
    }
}
