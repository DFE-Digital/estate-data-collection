using System.ComponentModel.DataAnnotations;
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

    [Required, MinLength(1)]
    public string DefaultGroup { get; set; } = ContractGroupNames.Default;

    public Dictionary<string, ContractGroupProfile> Groups { get; set; } = CreateDefaultGroups();

    public ContractGroupProfile ResolveProfile(string? group)
    {
        var normalised = ContractGroupNames.Normalise(string.IsNullOrWhiteSpace(group) ? DefaultGroup : group);

        if (Groups is { Count: > 0 })
        {
            if (Groups.TryGetValue(normalised, out var direct) && direct is not null)
            {
                return EnsureGroupName(direct, normalised);
            }

            foreach (var (key, profile) in Groups)
            {
                if (profile is not null &&
                    string.Equals(key?.Trim(), normalised, StringComparison.OrdinalIgnoreCase))
                {
                    return EnsureGroupName(profile, normalised);
                }
            }
        }

        return CreateBuiltInFallback(normalised);
    }

    private static ContractGroupProfile EnsureGroupName(ContractGroupProfile profile, string normalisedGroup)
    {
        if (!string.IsNullOrWhiteSpace(profile.Name))
        {
            return profile;
        }

        // Never mutate shared singleton ContractGroupProfile entries in place on read.
        return new ContractGroupProfile
        {
            Name = normalisedGroup,
            PermissionPolicy = profile.PermissionPolicy,
            StepDefaults = profile.StepDefaults is { Count: > 0 }
                ? new Dictionary<string, bool>(profile.StepDefaults, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
            AllowSchemaOptOut = profile.AllowSchemaOptOut,
            AnalyserProfile = profile.AnalyserProfile ?? ContractAnalyserProfile.CreateSubmissionDefault(),
            UpdatePolicy = profile.UpdatePolicy ?? SchemaUpdatePolicy.CreateSubmissionDefault()
        };
    }

    private static ContractGroupProfile CreateBuiltInFallback(string normalisedGroup)
    {
        return new ContractGroupProfile
        {
            Name = normalisedGroup,
            PermissionPolicy = null,
            StepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
            AnalyserProfile = ContractAnalyserProfile.CreateSubmissionDefault(),
            UpdatePolicy = SchemaUpdatePolicy.CreateSubmissionDefault()
        };
    }

    private static Dictionary<string, ContractGroupProfile> CreateDefaultGroups()
    {
        return new Dictionary<string, ContractGroupProfile>(StringComparer.OrdinalIgnoreCase)
        {
            [ContractGroupNames.Submission] = ContractGroupProfile.CreateSubmissionDefault()
        };
    }
}
