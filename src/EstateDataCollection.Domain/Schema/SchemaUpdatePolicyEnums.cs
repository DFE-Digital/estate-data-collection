namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Classification of an incoming Semantic Version relative to the existing latest/active version
/// for the same contract group and schema name.
/// </summary>
public enum SemVerBumpKind
{
    Initial = 0,
    Patch = 1,
    Minor = 2,
    Major = 3,
    SameOrLower = 4
}

/// <summary>
/// Action taken during draft schema ingestion when a candidate contract passes pre-flight verification.
/// </summary>
public enum SchemaIngestionAction
{
    StageAsValidated = 0,
    AutoActivate = 1,
    Reject = 2
}

/// <summary>
/// Governance policy applied when an operator activates a schema without specifying an explicit EffectiveFromUtc date.
/// </summary>
public enum MissingEffectiveDatePolicy
{
    WarnAndPrompt = 0,
    DefaultToImmediateUtcNow = 1,
    RequireExplicitDate = 2
}

/// <summary>
/// Governance policy applied when activating a schema while one or more other versions of the same schema are already Active.
/// </summary>
public enum ActiveVersionConflictPolicy
{
    WarnAndPrompt = 0,
    AutoRetirePrevious = 1,
    AutoDeprecatePrevious = 2,
    AllowParallel = 3,
    Block = 4
}

/// <summary>
/// Explicit operator choice for resolving an active-version conflict during Validated -> Active promotion.
/// </summary>
public enum ActiveVersionConflictResolution
{
    RetirePreviousImmediately = 0,
    DeprecatePrevious = 1,
    RunInParallel = 2,
    ScheduleInstead = 3
}

/// <summary>
/// Determines how in-flight submission sessions resolve newer active schema versions within the same contract group.
/// </summary>
public enum InFlightPinningStrategy
{
    ExactVersion = 0,
    FloatPatch = 1,
    FloatMinor = 2,
    FloatLatestActive = 3
}

/// <summary>
/// Configurable severity for an individual ContractConsistencyAnalyser or verification check category.
/// </summary>
public enum AnalyserCheckSeverity
{
    Off = 0,
    Warning = 1,
    Error = 2
}
