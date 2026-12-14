namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Declarative configuration profile for a contract group (e.g. submission, qa-ingest, qa-results).
/// Controls default pipeline mapping, permission policy, layered workflow step defaults,
/// static analyser check severities, and platform-owned schema update/activation governance (ADR 0029).
/// </summary>
public sealed class ContractGroupProfile
{
    public string Name { get; set; } = ContractGroupNames.Default;

    /// <summary>
    /// Default workflow pipeline key used when a schema in this group does not specify an explicit PipelineKey.
    /// </summary>
    public string DefaultPipelineKey { get; set; } = "Default";

    /// <summary>
    /// Optional permission policy identifier governing API/Admin access and sign-off rights for this group.
    /// </summary>
    public string? PermissionPolicy { get; set; }

    /// <summary>
    /// Group-level default on/off switches per workflow step address.
    /// Layered between instance defaults (ValidationOptions.WorkflowStepDefaults) and per-schema overrides.
    /// </summary>
    public Dictionary<string, bool> StepDefaults { get; set; } = new(StringComparer.OrdinalIgnoreCase);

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
        DefaultPipelineKey = "Default",
        PermissionPolicy = "submission-admin",
        StepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
        AnalyserProfile = ContractAnalyserProfile.CreateSubmissionDefault(),
        UpdatePolicy = SchemaUpdatePolicy.CreateSubmissionDefault()
    };

    public static ContractGroupProfile CreateQaIngestDefault() => new()
    {
        Name = ContractGroupNames.QaIngest,
        DefaultPipelineKey = "qa-ingest",
        PermissionPolicy = "qa-admin",
        StepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["identifier-extraction"] = false,
            ["cross-submission-enrichment"] = false,
            ["cde-view-enrichment"] = false
        },
        AnalyserProfile = ContractAnalyserProfile.CreateInternalContractDefault(),
        UpdatePolicy = SchemaUpdatePolicy.CreateQaIngestDefault()
    };

    public static ContractGroupProfile CreateQaResultsDefault() => new()
    {
        Name = ContractGroupNames.QaResults,
        DefaultPipelineKey = "qa-results",
        PermissionPolicy = "qa-admin",
        StepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["identifier-extraction"] = false,
            ["cross-submission-enrichment"] = false,
            ["cde-view-enrichment"] = false
        },
        AnalyserProfile = ContractAnalyserProfile.CreateInternalContractDefault(),
        UpdatePolicy = SchemaUpdatePolicy.CreateQaResultsDefault()
    };
}
