using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Tests.Unit.TestHelpers;

/// <summary>
/// Test-only contract group presets replacing previously hardcoded placeholder groups,
/// verifying that custom internal groups work purely through <see cref="ContractGroupOptions"/>.
/// </summary>
internal static class TestContractGroups
{
    public const string InternalGoverned = "internal-governed";
    public const string InternalRapid = "internal-rapid";

    public static SchemaUpdatePolicy CreateInternalGovernedUpdatePolicy() => new()
    {
        AutoIncrementInternalVersion = true,
        AutoIncrementPatchWhenSameOrLower = false,
        InitialVersion = SchemaIngestionAction.StageAsValidated,
        Patch = SchemaIngestionAction.AutoActivate,
        Minor = SchemaIngestionAction.StageAsValidated,
        Major = SchemaIngestionAction.StageAsValidated,
        SameOrLower = SchemaIngestionAction.Reject,
        MissingEffectiveDate = MissingEffectiveDatePolicy.WarnAndPrompt,
        ExistingActiveVersion = ActiveVersionConflictPolicy.WarnAndPrompt,
        InFlightPinning = InFlightPinningStrategy.FloatPatch
    };

    public static SchemaUpdatePolicy CreateInternalRapidUpdatePolicy() => new()
    {
        AutoIncrementInternalVersion = true,
        AutoIncrementPatchWhenSameOrLower = true,
        InitialVersion = SchemaIngestionAction.AutoActivate,
        Patch = SchemaIngestionAction.AutoActivate,
        Minor = SchemaIngestionAction.AutoActivate,
        Major = SchemaIngestionAction.StageAsValidated,
        SameOrLower = SchemaIngestionAction.AutoActivate,
        MissingEffectiveDate = MissingEffectiveDatePolicy.DefaultToImmediateUtcNow,
        ExistingActiveVersion = ActiveVersionConflictPolicy.AutoRetirePrevious,
        InFlightPinning = InFlightPinningStrategy.FloatLatestActive
    };

    public static ContractGroupProfile CreateInternalGovernedProfile(string name = InternalGoverned) => new()
    {
        Name = name,
        StepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["identifier-extraction"] = false,
            ["cross-submission-enrichment"] = false,
            ["cde-view-enrichment"] = false
        },
        AnalyserProfile = ContractAnalyserProfile.CreateInternalContractDefault(),
        UpdatePolicy = CreateInternalGovernedUpdatePolicy()
    };

    public static ContractGroupProfile CreateInternalRapidProfile(string name = InternalRapid) => new()
    {
        Name = name,
        StepDefaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["identifier-extraction"] = false,
            ["cross-submission-enrichment"] = false,
            ["cde-view-enrichment"] = false
        },
        AnalyserProfile = ContractAnalyserProfile.CreateInternalContractDefault(),
        UpdatePolicy = CreateInternalRapidUpdatePolicy()
    };

    public static ContractGroupOptions CreateOptionsWithInternalGroups()
    {
        var options = new ContractGroupOptions();
        options.Groups[InternalGoverned] = CreateInternalGovernedProfile();
        options.Groups[InternalRapid] = CreateInternalRapidProfile();
        return options;
    }
}
