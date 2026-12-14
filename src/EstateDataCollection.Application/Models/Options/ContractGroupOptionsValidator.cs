using EstateDataCollection.Domain.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Models.Options;

/// <summary>
/// Validates <see cref="ContractGroupOptions"/> and every nested <see cref="ContractGroupProfile"/>,
/// <see cref="SchemaUpdatePolicy"/>, and <see cref="ContractAnalyserProfile"/> configuration value.
/// </summary>
public sealed class ContractGroupOptionsValidator : IValidateOptions<ContractGroupOptions>
{
    public ValidateOptionsResult Validate(string? name, ContractGroupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(options.DefaultGroup))
        {
            errors.Add("ContractGroups:DefaultGroup must be a non-empty contract group name.");
        }

        if (options.Groups is not null)
        {
            foreach (var (key, profile) in options.Groups)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    errors.Add("ContractGroups:Groups cannot contain an empty or whitespace group key.");
                    continue;
                }

                var trimmedKey = key.Trim();
                var prefix = $"ContractGroups:Groups:{trimmedKey}";

                if (profile is null)
                {
                    errors.Add($"{prefix} cannot be null.");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(profile.Name) &&
                    !string.Equals(profile.Name.Trim(), trimmedKey, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"{prefix}:Name '{profile.Name}' does not match dictionary key '{trimmedKey}'.");
                }

                if (profile.UpdatePolicy is not null)
                {
                    ValidateUpdatePolicy(profile.UpdatePolicy, $"{prefix}:UpdatePolicy", errors);
                }

                if (profile.AnalyserProfile is not null)
                {
                    ValidateAnalyserProfile(profile.AnalyserProfile, $"{prefix}:AnalyserProfile", errors);
                }
            }
        }

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }

    private static void ValidateUpdatePolicy(SchemaUpdatePolicy policy, string prefix, List<string> errors)
    {
        ValidateEnum(policy.InitialVersion, $"{prefix}:InitialVersion", errors);
        ValidateEnum(policy.Patch, $"{prefix}:Patch", errors);
        ValidateEnum(policy.Minor, $"{prefix}:Minor", errors);
        ValidateEnum(policy.Major, $"{prefix}:Major", errors);
        ValidateEnum(policy.SameOrLower, $"{prefix}:SameOrLower", errors);
        ValidateEnum(policy.MissingEffectiveDate, $"{prefix}:MissingEffectiveDate", errors);
        ValidateEnum(policy.ExistingActiveVersion, $"{prefix}:ExistingActiveVersion", errors);
        ValidateEnum(policy.InFlightPinning, $"{prefix}:InFlightPinning", errors);
    }

    private static void ValidateAnalyserProfile(ContractAnalyserProfile analyser, string prefix, List<string> errors)
    {
        ValidateEnum(analyser.IdentifierAlignment, $"{prefix}:IdentifierAlignment", errors);
        ValidateEnum(analyser.RuleFieldExistence, $"{prefix}:RuleFieldExistence", errors);
        ValidateEnum(analyser.RuleFieldCasing, $"{prefix}:RuleFieldCasing", errors);
        ValidateEnum(analyser.RuleTargetPaths, $"{prefix}:RuleTargetPaths", errors);
        ValidateEnum(analyser.RuleDependencies, $"{prefix}:RuleDependencies", errors);
        ValidateEnum(analyser.EnumLiterals, $"{prefix}:EnumLiterals", errors);
        ValidateEnum(analyser.ThresholdInversions, $"{prefix}:ThresholdInversions", errors);
        ValidateEnum(analyser.RequiredVsOptionalConflicts, $"{prefix}:RequiredVsOptionalConflicts", errors);
        ValidateEnum(analyser.DisabledStepAmbientReferences, $"{prefix}:DisabledStepAmbientReferences", errors);
    }

    private static void ValidateEnum<TEnum>(TEnum value, string fieldPath, List<string> errors)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            errors.Add($"{fieldPath} '{value}' is not a valid {typeof(TEnum).Name} value.");
        }
    }
}
