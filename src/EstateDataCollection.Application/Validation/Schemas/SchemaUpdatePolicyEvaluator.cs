using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Validation.Schemas;

/// <summary>
/// Evaluates platform-owned SemVer ingestion rules and Validated -> Active activation guardrails (ADR 0029).
/// </summary>
public sealed class SchemaUpdatePolicyEvaluator : ISchemaUpdatePolicyEvaluator
{
    private static readonly IReadOnlyList<Node<ActiveVersionConflictResolution>> AllConflictResolutions =
    [
        ActiveVersionConflictResolution.RetirePreviousImmediately.ToNode(),
        ActiveVersionConflictResolution.DeprecatePrevious.ToNode(),
        ActiveVersionConflictResolution.RunInParallel.ToNode(),
        ActiveVersionConflictResolution.ScheduleInstead.ToNode()
    ];

    public SchemaIngestionPolicyDecision EvaluateIngestion(
        ContractGroupProfile groupProfile,
        string schemaName,
        string? incomingSemanticVersion,
        IReadOnlyList<SchemaMetadata> existingVersions,
        int? requestedInternalVersion = null)
    {
        ArgumentNullException.ThrowIfNull(groupProfile);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaName);

        var normalisedGroup = ContractGroupNames.Normalise(groupProfile.Name);
        var policy = groupProfile.UpdatePolicy ?? SchemaUpdatePolicy.CreateSubmissionDefault();

        var existingList = existingVersions ?? [];
        var maxExistingInternalVersion = existingList.Count == 0
            ? 0
            : existingList.Max(v => v.Version);

        var sameGroupLiveVersions = existingList
            .Where(v => string.Equals(ContractGroupNames.Normalise(v.Group), normalisedGroup, StringComparison.OrdinalIgnoreCase) &&
                        v.State is not (SchemaLifecycleState.Invalid or SchemaLifecycleState.Deleted))
            .ToArray();

        // Assign monotonic internal integer version (preserving explicit legacy version when no SemVer is supplied)
        var hasIncomingSemVer = SemanticVersionValue.TryParse(incomingSemanticVersion, out var parsedIncoming);
        var assignedInternalVersion = DetermineInternalVersion(
            requestedInternalVersion,
            existingList,
            maxExistingInternalVersion,
            hasIncomingSemVer,
            policy.AutoIncrementInternalVersion);

        if (!hasIncomingSemVer)
        {
            var legacyBump = sameGroupLiveVersions.Length == 0
                ? SemVerBumpKind.Initial
                : SemVerBumpKind.Patch;

            var legacyAction = policy.GetIngestionAction(legacyBump);
            // Legacy integer-only uploads never reject simply for lacking SemVer unless explicitly configured on Initial/Patch
            return new SchemaIngestionPolicyDecision(
                Action: legacyAction,
                BumpKind: legacyBump,
                AssignedInternalVersion: assignedInternalVersion,
                EffectiveSemanticVersion: null,
                BaselineSemanticVersion: null);
        }

        SemanticVersionValue? baselineSemVer = null;
        foreach (var existing in sameGroupLiveVersions)
        {
            if (SemanticVersionValue.TryParse(existing.SemanticVersion, out var existingSemVer) &&
                (baselineSemVer is null || existingSemVer.CompareTo(baselineSemVer.Value) > 0))
            {
                baselineSemVer = existingSemVer;
            }
        }

        var bumpKind = parsedIncoming.ClassifyBumpFrom(baselineSemVer);
        var effectiveSemVer = parsedIncoming;
        SchemaIngestionAction action;

        if (bumpKind == SemVerBumpKind.SameOrLower &&
            policy.AutoIncrementPatchWhenSameOrLower &&
            baselineSemVer.HasValue)
        {
            effectiveSemVer = baselineSemVer.Value.IncrementPatch();
            action = policy.SameOrLower == SchemaIngestionAction.Reject
                ? policy.Patch
                : policy.SameOrLower;
        }
        else
        {
            action = policy.GetIngestionAction(bumpKind);
        }

        string? rejectionReason = null;
        if (action == SchemaIngestionAction.Reject)
        {
            rejectionReason = baselineSemVer.HasValue
                ? $"Incoming semantic version '{parsedIncoming}' ({bumpKind}) is rejected relative to existing version '{baselineSemVer.Value}' by group '{normalisedGroup}' update policy."
                : $"Incoming semantic version '{parsedIncoming}' ({bumpKind}) is rejected by group '{normalisedGroup}' update policy.";
        }

        return new SchemaIngestionPolicyDecision(
            Action: action,
            BumpKind: bumpKind,
            AssignedInternalVersion: assignedInternalVersion,
            EffectiveSemanticVersion: effectiveSemVer.ToString(),
            BaselineSemanticVersion: baselineSemVer?.ToString(),
            RejectionReason: rejectionReason);
    }

    public SchemaActivationPolicyDecision EvaluateActivation(
        ContractGroupProfile groupProfile,
        SchemaMetadata targetSchema,
        DateTimeOffset? requestedEffectiveFromUtc,
        DateTimeOffset? requestedEffectiveToUtc,
        SchemaLifecycleState? requestedState,
        IReadOnlyList<SchemaMetadata> existingVersions,
        ActiveVersionConflictResolution? conflictResolution = null,
        bool confirmMissingEffectiveDate = false,
        DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(groupProfile);
        ArgumentNullException.ThrowIfNull(targetSchema);

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var normalisedGroup = ContractGroupNames.Normalise(groupProfile.Name);
        var policy = groupProfile.UpdatePolicy ?? SchemaUpdatePolicy.CreateSubmissionDefault();

        var isActivatingState = requestedState == SchemaLifecycleState.Active;
        var isSchedulingOrActivating = isActivatingState || requestedEffectiveFromUtc.HasValue;

        // Non-activation operations (Deprecate, Retire, or metadata-only IdentifierConfig/ValidationPolicy edits)
        if (!isSchedulingOrActivating ||
            requestedState is SchemaLifecycleState.Deprecated or SchemaLifecycleState.Retired)
        {
            return new SchemaActivationPolicyDecision(
                Outcome: SchemaActivationPolicyOutcome.Allowed,
                ResolvedEffectiveFromUtc: requestedEffectiveFromUtc,
                VersionsToRetire: [],
                VersionsToDeprecate: []);
        }

        var warnings = new List<string>();
        var missingEffectiveDateWarning = false;
        var hasActiveVersionConflict = false;
        var resolvedEffectiveFrom = requestedEffectiveFromUtc;

        // 1. Evaluate ScheduleInstead choice explicitly
        if (conflictResolution == ActiveVersionConflictResolution.ScheduleInstead)
        {
            if (requestedEffectiveFromUtc.HasValue && requestedEffectiveFromUtc.Value > now)
            {
                // Explicit future schedule chosen — allowed without disturbing currently active versions
                return new SchemaActivationPolicyDecision(
                    Outcome: SchemaActivationPolicyOutcome.Allowed,
                    ResolvedEffectiveFromUtc: requestedEffectiveFromUtc,
                    VersionsToRetire: [],
                    VersionsToDeprecate: []);
            }

            if (policy.ExistingActiveVersion == ActiveVersionConflictPolicy.WarnAndPrompt)
            {
                warnings.Add(
                    "Provide a future EffectiveFromUtc date/time to schedule this schema instead of activating it immediately.");

                var activeForSchedule = FindConflictingActiveVersions(targetSchema, normalisedGroup, existingVersions, now);
                return BuildConfirmationDecision(
                    targetSchema,
                    normalisedGroup,
                    missingEffectiveDateWarning: !requestedEffectiveFromUtc.HasValue,
                    hasActiveVersionConflict: activeForSchedule.Count > 0,
                    warnings,
                    activeForSchedule,
                    resolvedEffectiveFrom);
            }
        }

        // 2. Evaluate missing EffectiveFromUtc when activating immediately
        if (isActivatingState && !requestedEffectiveFromUtc.HasValue)
        {
            switch (policy.MissingEffectiveDate)
            {
                case MissingEffectiveDatePolicy.RequireExplicitDate:
                    return new SchemaActivationPolicyDecision(
                        Outcome: SchemaActivationPolicyOutcome.Blocked,
                        ResolvedEffectiveFromUtc: null,
                        VersionsToRetire: [],
                        VersionsToDeprecate: [],
                        BlockingError: Error.Validation(
                            ErrorCodes.SchemaEffectiveDateRequired,
                            new
                            {
                                SchemaName = targetSchema.Name,
                                targetSchema.Version,
                                Group = normalisedGroup
                            }));

                case MissingEffectiveDatePolicy.WarnAndPrompt when !confirmMissingEffectiveDate:
                    missingEffectiveDateWarning = true;
                    warnings.Add(
                        $"No EffectiveFromUtc date was specified for '{targetSchema.Name}' v{targetSchema.Version}. Activating now will immediately set EffectiveFromUtc to the current UTC timestamp.");
                    break;

                default:
                    resolvedEffectiveFrom = now;
                    break;
            }
        }

        // 3. Evaluate active-version conflict when activating immediately
        // A future-dated Activate is scheduled for the future and must not retire currently active versions now.
        var isImmediateActivation = resolvedEffectiveFrom.HasValue
            ? resolvedEffectiveFrom.Value <= now
            : isActivatingState;

        var activeVersions = isImmediateActivation
            ? FindConflictingActiveVersions(targetSchema, normalisedGroup, existingVersions, now)
            : [];

        var versionsToRetire = new List<SchemaMetadata>();
        var versionsToDeprecate = new List<SchemaMetadata>();

        if (activeVersions.Count > 0)
        {
            // Platform-owned ExistingActiveVersion policy ALWAYS takes precedence over caller-supplied conflictResolution.
            // Caller-supplied conflictResolution is only honoured under WarnAndPrompt.
            switch (policy.ExistingActiveVersion)
            {
                case ActiveVersionConflictPolicy.Block:
                    return new SchemaActivationPolicyDecision(
                        Outcome: SchemaActivationPolicyOutcome.Blocked,
                        ResolvedEffectiveFromUtc: resolvedEffectiveFrom,
                        VersionsToRetire: [],
                        VersionsToDeprecate: [],
                        BlockingError: Error.Conflict(
                            ErrorCodes.SchemaActiveVersionConflict,
                            new
                            {
                                SchemaName = targetSchema.Name,
                                targetSchema.Version,
                                Group = normalisedGroup
                            }));

                case ActiveVersionConflictPolicy.AutoRetirePrevious:
                    versionsToRetire.AddRange(activeVersions);
                    break;

                case ActiveVersionConflictPolicy.AutoDeprecatePrevious:
                    versionsToDeprecate.AddRange(activeVersions);
                    break;

                case ActiveVersionConflictPolicy.AllowParallel:
                    break;

                case ActiveVersionConflictPolicy.WarnAndPrompt:
                    if (conflictResolution.HasValue)
                    {
                        switch (conflictResolution.Value)
                        {
                            case ActiveVersionConflictResolution.RetirePreviousImmediately:
                                versionsToRetire.AddRange(activeVersions);
                                break;
                            case ActiveVersionConflictResolution.DeprecatePrevious:
                                versionsToDeprecate.AddRange(activeVersions);
                                break;
                            case ActiveVersionConflictResolution.RunInParallel:
                                break;
                        }
                    }
                    else
                    {
                        hasActiveVersionConflict = true;
                        var versionList = string.Join(", ", activeVersions.Select(FormatVersionLabel));
                        warnings.Add(
                            $"Schema '{targetSchema.Name}' already has active version(s): {versionList}. Choose whether to retire, deprecate, run in parallel, or schedule for a future date.");
                    }
                    break;
            }
        }

        if (missingEffectiveDateWarning || hasActiveVersionConflict)
        {
            return BuildConfirmationDecision(
                targetSchema,
                normalisedGroup,
                missingEffectiveDateWarning,
                hasActiveVersionConflict,
                warnings,
                activeVersions,
                resolvedEffectiveFrom);
        }

        return new SchemaActivationPolicyDecision(
            Outcome: SchemaActivationPolicyOutcome.Allowed,
            ResolvedEffectiveFromUtc: resolvedEffectiveFrom ?? (isActivatingState ? now : null),
            VersionsToRetire: versionsToRetire,
            VersionsToDeprecate: versionsToDeprecate);
    }

    private static int DetermineInternalVersion(
        int? requestedInternalVersion,
        IReadOnlyList<SchemaMetadata> existingVersions,
        int maxExistingInternalVersion,
        bool hasIncomingSemVer,
        bool autoIncrementInternalVersion)
    {
        if (!requestedInternalVersion.HasValue)
        {
            return Math.Max(1, maxExistingInternalVersion + 1);
        }

        var alreadyExists = existingVersions.Any(v => v.Version == requestedInternalVersion.Value);
        if (alreadyExists && hasIncomingSemVer && autoIncrementInternalVersion)
        {
            return Math.Max(1, maxExistingInternalVersion + 1);
        }

        return requestedInternalVersion.Value;
    }

    private static IReadOnlyList<SchemaMetadata> FindConflictingActiveVersions(
        SchemaMetadata targetSchema,
        string normalisedGroup,
        IReadOnlyList<SchemaMetadata>? existingVersions,
        DateTimeOffset now)
    {
        if (existingVersions is not { Count: > 0 })
        {
            return [];
        }

        return existingVersions
            .Where(v => v.Version != targetSchema.Version &&
                        string.Equals(ContractGroupNames.Normalise(v.Group), normalisedGroup, StringComparison.OrdinalIgnoreCase) &&
                        v.IsActiveAt(now))
            .OrderByDescending(v => v.Version)
            .ToArray();
    }

    private static SchemaActivationPolicyDecision BuildConfirmationDecision(
        SchemaMetadata targetSchema,
        string normalisedGroup,
        bool missingEffectiveDateWarning,
        bool hasActiveVersionConflict,
        IReadOnlyList<string> warnings,
        IReadOnlyList<SchemaMetadata> activeVersions,
        DateTimeOffset? resolvedEffectiveFrom)
    {
        return new SchemaActivationPolicyDecision(
            Outcome: SchemaActivationPolicyOutcome.RequiresConfirmation,
            ResolvedEffectiveFromUtc: resolvedEffectiveFrom,
            VersionsToRetire: [],
            VersionsToDeprecate: [],
            ConfirmationPrompt: new SchemaActivationConfirmationPrompt(
                SchemaName: targetSchema.Name,
                TargetVersion: targetSchema.Version,
                Group: normalisedGroup,
                SemanticVersion: targetSchema.SemanticVersion,
                MissingEffectiveDateWarning: missingEffectiveDateWarning,
                HasActiveVersionConflict: hasActiveVersionConflict,
                Warnings: warnings.ToArray(),
                ActiveVersions: activeVersions
                    .Select(v => new ActiveSchemaVersionSummary(
                        Version: v.Version,
                        SemanticVersion: v.SemanticVersion,
                        State: v.State.ToNode(),
                        EffectiveFromUtc: v.EffectiveFromUtc,
                        EffectiveToUtc: v.EffectiveToUtc))
                    .ToArray(),
                AllowedResolutions: hasActiveVersionConflict ? AllConflictResolutions : []));
    }

    private static string FormatVersionLabel(SchemaMetadata schema)
    {
        return string.IsNullOrWhiteSpace(schema.SemanticVersion)
            ? $"v{schema.Version}"
            : $"v{schema.Version} ({schema.SemanticVersion})";
    }
}
