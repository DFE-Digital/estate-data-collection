using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.Workflow.Engine.Resolvers;

/// <summary>
/// Result of resolving a workflow step's effective activation state including whether a
/// <see cref="WorkflowStepGovernanceTier"/> clamp blocked an unauthorised disable attempt (ADR 0032).
/// </summary>
public sealed record WorkflowStepActivationDecision(
    bool Enabled,
    bool GovernanceOverrideBlocked = false,
    string? BlockedReason = null);

/// <summary>
/// Resolves effective workflow step activation across configuration layers with fail-closed
/// <see cref="WorkflowStepGovernanceTier"/> enforcement (ADR 0028, ADR 0029, ADR 0032):
/// 1. Step code default (<see cref="IWorkflowStep.DefaultEnabled"/>)
/// 2. Instance configuration default (<see cref="ValidationOptions.WorkflowStepDefaults"/>)
/// 3. Contract group default (<see cref="ContractGroupProfile.StepDefaults"/>)
/// 4. Per-schema/proforma override (<see cref="SchemaValidationPolicy.Steps"/>) — subject to governance tier
/// </summary>
public static class WorkflowStepActivationResolver
{
    public static bool IsStepEnabled(
        string stepName,
        bool defaultEnabled,
        SchemaValidationPolicy? policy,
        ValidationOptions? options,
        ContractGroupProfile? groupProfile = null,
        WorkflowStepGovernanceTier governanceTier = WorkflowStepGovernanceTier.SchemaConfigurable,
        SchemaFilePolicy? filePolicy = null)
    {
        return ResolveStepActivation(
            stepName,
            defaultEnabled,
            policy,
            options,
            groupProfile,
            governanceTier,
            filePolicy).Enabled;
    }

    public static WorkflowStepActivationDecision ResolveStepActivation(
        string stepName,
        bool defaultEnabled,
        SchemaValidationPolicy? policy,
        ValidationOptions? options,
        ContractGroupProfile? groupProfile = null,
        WorkflowStepGovernanceTier governanceTier = WorkflowStepGovernanceTier.SchemaConfigurable,
        SchemaFilePolicy? filePolicy = null)
    {
        var enabled = defaultEnabled;
        var blocked = false;
        string? blockedReason = null;

        if (!string.IsNullOrWhiteSpace(stepName))
        {
            var hasInstanceDefault = TryGetInstanceDefault(options, stepName, out var instanceDefault);
            var groupDefault = false;
            var hasGroupDefault = groupProfile is not null &&
                                  groupProfile.TryGetStepDefault(stepName, out groupDefault);

            WorkflowStepPolicy? stepPolicy = null;
            var hasSchemaPolicy = policy is not null &&
                                  policy.TryGetStepPolicy(stepName, out stepPolicy) &&
                                  stepPolicy is not null;

            if (governanceTier == WorkflowStepGovernanceTier.SecurityInvariant)
            {
                var attemptedDisable =
                    (hasInstanceDefault && !instanceDefault) ||
                    (hasGroupDefault && !groupDefault) ||
                    (hasSchemaPolicy && !stepPolicy!.Enabled);

                return new WorkflowStepActivationDecision(
                    Enabled: true,
                    GovernanceOverrideBlocked: attemptedDisable,
                    BlockedReason: attemptedDisable
                        ? WorkflowMessages.GovernanceBlockedDisable(stepName, governanceTier)
                        : null);
            }

            if (hasInstanceDefault)
            {
                enabled = instanceDefault;
            }

            if (hasGroupDefault)
            {
                enabled = groupDefault;
            }

            // Layer 4: Auto-enable submission-files-enrichment whenever effective SchemaFilePolicy.Enabled == true
            // (explicit SchemaValidationPolicy.Steps override in Layer 5 may still turn it off if desired).
            if (string.Equals(stepName.Trim(), WorkflowStepIds.SubmissionFilesEnrichment, StringComparison.OrdinalIgnoreCase) &&
                filePolicy?.Enabled == true)
            {
                enabled = true;
            }

            if (hasSchemaPolicy)
            {
                var requestedEnabled = stepPolicy!.Enabled;
                switch (governanceTier)
                {
                    case WorkflowStepGovernanceTier.PlatformGoverned:
                        // Platform-governed steps ignore schema overrides completely (fail-closed).
                        if (!requestedEnabled && enabled)
                        {
                            blocked = true;
                            blockedReason = WorkflowMessages.GovernanceBlockedDisable(stepName, governanceTier);
                        }
                        break;

                    case WorkflowStepGovernanceTier.GroupGoverned:
                        if (requestedEnabled)
                        {
                            enabled = true;
                        }
                        else if (groupProfile?.AllowSchemaOptOut == true)
                        {
                            enabled = false;
                        }
                        else if (enabled)
                        {
                            blocked = true;
                            blockedReason = WorkflowMessages.GovernanceBlockedDisable(stepName, governanceTier);
                        }
                        break;

                    case WorkflowStepGovernanceTier.SchemaConfigurable:
                    default:
                        enabled = requestedEnabled;
                        break;
                }
            }
        }

        return new WorkflowStepActivationDecision(enabled, blocked, blockedReason);
    }

    /// <summary>
    /// Determines whether a schema's <see cref="WorkflowStepPolicy.Operations"/> list is permitted to narrow
    /// when a step runs (ADR 0032). Protected tiers reject operation narrowing to prevent silent bypasses.
    /// </summary>
    public static bool CanSchemaRestrictOperations(
        WorkflowStepGovernanceTier governanceTier,
        ContractGroupProfile? groupProfile = null)
    {
        return governanceTier switch
        {
            WorkflowStepGovernanceTier.SecurityInvariant => false,
            WorkflowStepGovernanceTier.PlatformGoverned => false,
            WorkflowStepGovernanceTier.GroupGoverned => groupProfile?.AllowSchemaOptOut == true,
            _ => true
        };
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
