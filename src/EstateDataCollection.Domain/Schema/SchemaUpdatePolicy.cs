namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Platform-owned schema update, promotion, activation, and in-flight pinning policy for a contract group (ADR 0029).
/// Configured strictly via platform options (never overridable from ODCS YAML or JSON Schema files).
/// </summary>
public sealed class SchemaUpdatePolicy
{
    /// <summary>
    /// Always auto-increment the internal monotonic integer version (v1, v2, ...) when ingesting an accepted update.
    /// </summary>
    public bool AutoIncrementInternalVersion { get; set; } = true;

    /// <summary>
    /// When true and an incoming SemVer is SameOrLower than the current latest version, automatically bumps
    /// the patch segment (e.g. 1.0.0 -> 1.0.1) instead of rejecting.
    /// </summary>
    public bool AutoIncrementPatchWhenSameOrLower { get; set; } = false;

    public SchemaIngestionAction InitialVersion { get; set; } = SchemaIngestionAction.StageAsValidated;
    public SchemaIngestionAction Patch { get; set; } = SchemaIngestionAction.StageAsValidated;
    public SchemaIngestionAction Minor { get; set; } = SchemaIngestionAction.StageAsValidated;
    public SchemaIngestionAction Major { get; set; } = SchemaIngestionAction.StageAsValidated;
    public SchemaIngestionAction SameOrLower { get; set; } = SchemaIngestionAction.Reject;

    public MissingEffectiveDatePolicy MissingEffectiveDate { get; set; } = MissingEffectiveDatePolicy.WarnAndPrompt;
    public ActiveVersionConflictPolicy ExistingActiveVersion { get; set; } = ActiveVersionConflictPolicy.WarnAndPrompt;
    public InFlightPinningStrategy InFlightPinning { get; set; } = InFlightPinningStrategy.ExactVersion;

    public SchemaIngestionAction GetIngestionAction(SemVerBumpKind bumpKind) => bumpKind switch
    {
        SemVerBumpKind.Initial => InitialVersion,
        SemVerBumpKind.Patch => Patch,
        SemVerBumpKind.Minor => Minor,
        SemVerBumpKind.Major => Major,
        SemVerBumpKind.SameOrLower => SameOrLower,
        _ => SchemaIngestionAction.Reject
    };

    public static SchemaUpdatePolicy CreateSubmissionDefault() => new()
    {
        AutoIncrementInternalVersion = true,
        AutoIncrementPatchWhenSameOrLower = false,
        InitialVersion = SchemaIngestionAction.StageAsValidated,
        Patch = SchemaIngestionAction.StageAsValidated,
        Minor = SchemaIngestionAction.StageAsValidated,
        Major = SchemaIngestionAction.StageAsValidated,
        SameOrLower = SchemaIngestionAction.Reject,
        MissingEffectiveDate = MissingEffectiveDatePolicy.WarnAndPrompt,
        ExistingActiveVersion = ActiveVersionConflictPolicy.WarnAndPrompt,
        InFlightPinning = InFlightPinningStrategy.ExactVersion
    };

    public static SchemaUpdatePolicy CreateQaIngestDefault() => new()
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

    public static SchemaUpdatePolicy CreateQaResultsDefault() => new()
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
}
