using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Workflow.Engine.Resolvers;

/// <summary>
/// Resolves effective workflow step activation across configuration layers:
/// 1. Step code default (<see cref="IWorkflowStep.DefaultEnabled"/>)
/// 2. Instance configuration default (<see cref="ValidationOptions.WorkflowStepDefaults"/>)
/// 3. Contract group default (<see cref="ContractGroupProfile.StepDefaults"/>)
/// 4. Per-schema/proforma override (<see cref="SchemaValidationPolicy.Steps"/>)
/// </summary>
public static class WorkflowStepActivationResolver
{
    public static bool IsStepEnabled(
        string stepName,
        bool defaultEnabled,
        SchemaValidationPolicy? policy,
        ValidationOptions? options,
        ContractGroupProfile? groupProfile = null)
    {
        var enabled = defaultEnabled;

        if (!string.IsNullOrWhiteSpace(stepName))
        {
            if (TryGetInstanceDefault(options, stepName, out var instanceDefault))
            {
                enabled = instanceDefault;
            }

            if (groupProfile is not null &&
                groupProfile.TryGetStepDefault(stepName, out var groupDefault))
            {
                enabled = groupDefault;
            }

            if (policy is not null &&
                policy.TryGetStepPolicy(stepName, out var stepPolicy) &&
                stepPolicy is not null)
            {
                enabled = stepPolicy.Enabled;
            }
        }

        return enabled;
    }

    public static bool TryGetInstanceDefault(ValidationOptions? options, string stepName, out bool enabled)
    {
        enabled = false;
        var defaults = options?.WorkflowStepDefaults;
        if (defaults is not { Count: > 0 })
        {
            return false;
        }

        if (defaults.TryGetValue(stepName, out var direct))
        {
            enabled = direct;
            return true;
        }

        var trimmedStepName = stepName.Trim();
        foreach (var (key, value) in defaults)
        {
            if (string.Equals(key?.Trim(), trimmedStepName, StringComparison.OrdinalIgnoreCase))
            {
                enabled = value;
                return true;
            }
        }

        return false;
    }
}
