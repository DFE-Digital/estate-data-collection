using EstateDataCollection.Common.Markers;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Models.Options;

/// <summary>
/// Platform-owned contract group configuration bound from the <c>ContractGroups</c> section (ADR 0007, ADR 0029).
/// Individual ODCS YAML or JSON Schema files cannot override group update policies.
/// </summary>
public sealed class ContractGroupOptions : IOption<ContractGroupOptions>
{
    public static string SectionName => "ContractGroups";

    public string DefaultGroup { get; set; } = ContractGroupNames.Default;

    public Dictionary<string, ContractGroupProfile> Groups { get; set; } = CreateDefaultGroups();

    public ContractGroupProfile ResolveProfile(string? group)
    {
        var normalised = ContractGroupNames.Normalise(string.IsNullOrWhiteSpace(group) ? DefaultGroup : group);

        if (Groups is { Count: > 0 })
        {
            if (Groups.TryGetValue(normalised, out var direct))
            {
                return EnsureGroupName(direct, normalised);
            }

            foreach (var (key, profile) in Groups)
            {
                if (string.Equals(key?.Trim(), normalised, StringComparison.OrdinalIgnoreCase))
                {
                    return EnsureGroupName(profile, normalised);
                }
            }
        }

        return CreateBuiltInFallback(normalised);
    }

    private static ContractGroupProfile EnsureGroupName(ContractGroupProfile profile, string normalisedGroup)
    {
        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            profile.Name = normalisedGroup;
        }

        return profile;
    }

    private static ContractGroupProfile CreateBuiltInFallback(string normalisedGroup)
    {
        return normalisedGroup switch
        {
            ContractGroupNames.QaIngest => ContractGroupProfile.CreateQaIngestDefault(),
            ContractGroupNames.QaResults => ContractGroupProfile.CreateQaResultsDefault(),
            _ => new ContractGroupProfile
            {
                Name = normalisedGroup,
                DefaultPipelineKey = "default",
                PermissionPolicy = "submission-admin",
                StepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
                AnalyserProfile = ContractAnalyserProfile.CreateSubmissionDefault(),
                UpdatePolicy = SchemaUpdatePolicy.CreateSubmissionDefault()
            }
        };
    }

    private static Dictionary<string, ContractGroupProfile> CreateDefaultGroups()
    {
        return new Dictionary<string, ContractGroupProfile>(StringComparer.OrdinalIgnoreCase)
        {
            [ContractGroupNames.Submission] = ContractGroupProfile.CreateSubmissionDefault(),
            [ContractGroupNames.QaIngest] = ContractGroupProfile.CreateQaIngestDefault(),
            [ContractGroupNames.QaResults] = ContractGroupProfile.CreateQaResultsDefault()
        };
    }
}
