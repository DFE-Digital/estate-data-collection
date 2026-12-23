namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Declarative configuration profile for a contract group (e.g. <c>submission</c> or configured custom groups).
/// Controls permission policy metadata, layered workflow step defaults,
/// static analyser check severities, and platform-owned schema update/activation governance (ADR 0029).
/// </summary>
public sealed class ContractGroupProfile
{
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Optional reserved permission policy metadata governing API/Admin access and sign-off rights for this group
    /// (enforcement deferred per ADR 0029).
    /// </summary>
    public string? PermissionPolicy { get; set; } = null;

    /// <summary>
    /// Group-level default on/off switches per workflow step address.
    /// Layered between instance defaults (ValidationOptions.WorkflowStepDefaults) and per-schema overrides.
    /// </summary>
    public Dictionary<string, bool> StepDefaults { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether individual schemas belonging to this contract group may disable or narrow operations on
    /// <see cref="Workflow.WorkflowStepGovernanceTier.GroupGoverned"/> steps (ADR 0032).
    /// Defaults to <c>false</c> (fail-closed).
    /// </summary>
    public bool AllowSchemaOptOut { get; set; } = false;

    public ContractAnalyserProfile AnalyserProfile { get; set; } = ContractAnalyserProfile.CreateSubmissionDefault();

    public SchemaUpdatePolicy UpdatePolicy { get; set; } = SchemaUpdatePolicy.CreateSubmissionDefault();

    public bool TryGetStepDefault(string stepName, out bool enabled)
    {
        enabled = false;
        if (string.IsNullOrWhiteSpace(stepName) || StepDefaults is not { Count: > 0 })
        {
            return false;
        }

        if (StepDefaults.TryGetValue(stepName, out var direct))
        {
            enabled = direct;
            return true;
        }

        var trimmed = stepName.Trim();
        foreach (var (key, value) in StepDefaults)
        {
            if (string.Equals(key?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
            {
                enabled = value;
                return true;
            }
        }

        return false;
    }

    public static ContractGroupProfile CreateSubmissionDefault() => new()
    {
        Name = ContractGroupNames.Submission,
        PermissionPolicy = null,
        StepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
        AnalyserProfile = ContractAnalyserProfile.CreateSubmissionDefault(),
        UpdatePolicy = SchemaUpdatePolicy.CreateSubmissionDefault()
    };
}
