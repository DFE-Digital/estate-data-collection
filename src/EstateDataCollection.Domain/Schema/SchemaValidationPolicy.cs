using System.Text.Json.Nodes;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Per-schema-version validation policy governing severity gating, workflow step toggles/settings,
/// cross-submission draft referencing behaviour, keyed-array draft merging, server envelope stamping,
/// numeric tolerance overrides, and opaque dialect-specific options.
/// </summary>
public sealed record SchemaValidationPolicy
{
    public static SchemaValidationPolicy Default { get; } = new();

    /// <summary>
    /// Minimum severity threshold considered blocking when computing IsSuccessful / IsReadyToFinalise.
    /// Defaults to Error (so Critical and Error block, while Warning and Info do not).
    /// Setting Warning escalates warnings to fail IsSuccessful.
    /// </summary>
    public RuleSeverity FailOnMinimumSeverity { get; init; } = RuleSeverity.Error;

    /// <summary>
    /// Controls how cross-submission lookups handle references to unfinalised Draft sibling submissions.
    /// </summary>
    public CrossSubmissionDraftPolicy CrossSubmissionDraftPolicy { get; init; } =
        CrossSubmissionDraftPolicy.WarnOnDraftReferences;

    /// <summary>
    /// Optional numeric comparison tolerance override for this schema version.
    /// </summary>
    public decimal? NumericToleranceOverride { get; init; }

    /// <summary>
    /// Strategy for merging incremental draft payloads (<see cref="DraftMergeStrategy.Rfc7396"/> by default;
    /// opt-in <see cref="DraftMergeStrategy.KeyedArray"/> using <see cref="KeyedArrayMergeRules"/> or dialect defaults).
    /// </summary>
    public DraftMergeStrategy DraftMergeStrategy { get; init; } = DraftMergeStrategy.Rfc7396;

    /// <summary>
    /// Optional declarative keyed-array merge rules (array path -> key fields) used when merging incremental
    /// draft payloads under <see cref="DraftMergeStrategy.KeyedArray"/> (or whenever populated).
    /// </summary>
    public IReadOnlyList<KeyedArrayMergeRule>? KeyedArrayMergeRules { get; init; }

    /// <summary>
    /// Optional declarative server-authoritative envelope stamping and anti-spoofing policy applied
    /// during live submission draft/finalise operations.
    /// </summary>
    public ServerEnvelopePolicy? ServerEnvelope { get; init; }

    /// <summary>
    /// Optional opaque key-value options consumed by pluggable contract dialects
    /// (keeps core <see cref="SchemaValidationPolicy"/> completely dialect-agnostic).
    /// </summary>
    public IReadOnlyDictionary<string, JsonNode?>? DialectOptions { get; init; }

    /// <summary>
    /// Optional per-workflow-step activation and configuration overrides keyed by step address
    /// (e.g. "cross-submission-enrichment", "reference-data-enrichment").
    /// Steps omitted from this map fall back to instance defaults and each step's DefaultEnabled.
    /// </summary>
    public IReadOnlyDictionary<string, WorkflowStepPolicy> Steps { get; init; } =
        new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase);

    public bool TryGetDialectOptionBool(string key, out bool value)
    {
        value = false;
        if (string.IsNullOrWhiteSpace(key) || DialectOptions is not { Count: > 0 })
        {
            return false;
        }

        JsonNode? rawNode = null;
        if (!DialectOptions.TryGetValue(key, out rawNode))
        {
            foreach (var (k, v) in DialectOptions)
            {
                if (string.Equals(k?.Trim(), key.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    rawNode = v;
                    break;
                }
            }
        }

        if (rawNode is not JsonValue jv)
        {
            return false;
        }

        if (jv.TryGetValue<bool>(out value))
        {
            return true;
        }

        return jv.TryGetValue<string>(out var s) && bool.TryParse(s?.Trim(), out value);
    }

    public bool TryGetStepPolicy(string stepName, out WorkflowStepPolicy? policy)
    {
        policy = null;
        if (string.IsNullOrWhiteSpace(stepName) || Steps is not { Count: > 0 })
        {
            return false;
        }

        if (Steps.TryGetValue(stepName, out var direct))
        {
            policy = direct;
            return true;
        }

        foreach (var (key, value) in Steps)
        {
            if (string.Equals(key?.Trim(), stepName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                policy = value;
                return true;
            }
        }

        return false;
    }

    public SchemaValidationPolicy Normalise()
    {
        var normalisedSteps = new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase);
        if (Steps is { Count: > 0 })
        {
            foreach (var (key, value) in Steps)
            {
                if (string.IsNullOrWhiteSpace(key) || value is null)
                {
                    continue;
                }

                normalisedSteps[key.Trim()] = value.Normalise();
            }
        }

        var normalisedMergeRules = KeyedArrayMergeRules is { Count: > 0 }
            ? KeyedArrayMergeRules.Where(r => r is not null).Select(r => r.Normalise()).ToArray()
            : null;

        Dictionary<string, JsonNode?>? normalisedDialectOptions = null;
        if (DialectOptions is { Count: > 0 })
        {
            normalisedDialectOptions = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in DialectOptions)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    normalisedDialectOptions[key.Trim()] = value?.DeepClone();
                }
            }
        }

        return this with
        {
            KeyedArrayMergeRules = normalisedMergeRules,
            ServerEnvelope = ServerEnvelope?.Normalise(),
            DialectOptions = normalisedDialectOptions is { Count: > 0 } ? normalisedDialectOptions : null,
            Steps = normalisedSteps
        };
    }

    public Result ValidateDefinition()
    {
        if (!Enum.IsDefined(FailOnMinimumSeverity))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError("validationPolicy.failOnMinimumSeverity", DomainMessages.UnsupportedFailOnMinimumSeverity(FailOnMinimumSeverity))]);
        }

        if (!Enum.IsDefined(CrossSubmissionDraftPolicy))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError("validationPolicy.crossSubmissionDraftPolicy", DomainMessages.UnsupportedCrossSubmissionDraftPolicy(CrossSubmissionDraftPolicy))]);
        }

        if (!Enum.IsDefined(DraftMergeStrategy))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError("validationPolicy.draftMergeStrategy", $"Unsupported draftMergeStrategy '{DraftMergeStrategy}'.")]);
        }

        if (NumericToleranceOverride.HasValue && NumericToleranceOverride.Value < 0m)
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError("validationPolicy.numericToleranceOverride", DomainMessages.NumericToleranceMustBeNonNegative)]);
        }

        if (KeyedArrayMergeRules is { Count: > 0 })
        {
            for (var i = 0; i < KeyedArrayMergeRules.Count; i++)
            {
                var rule = KeyedArrayMergeRules[i];
                if (rule is null)
                {
                    continue;
                }

                var ruleVal = rule.ValidateDefinition($"validationPolicy.keyedArrayMergeRules[{i}]");
                if (ruleVal.IsFailure)
                {
                    return ruleVal;
                }
            }
        }

        if (ServerEnvelope is not null)
        {
            var envVal = ServerEnvelope.ValidateDefinition();
            if (envVal.IsFailure)
            {
                return envVal;
            }
        }

        if (Steps is { Count: > 0 })
        {
            foreach (var (stepKey, stepPolicy) in Steps)
            {
                if (string.IsNullOrWhiteSpace(stepKey))
                {
                    return Error.Validation(
                        ErrorCodes.SchemaVerificationFailed,
                        errors: [new ValidationError("validationPolicy.steps", DomainMessages.WorkflowStepKeyCannotBeEmpty)]);
                }

                if (stepPolicy is not null)
                {
                    var stepValidation = stepPolicy.ValidateDefinition(stepKey.Trim());
                    if (stepValidation.IsFailure)
                    {
                        return stepValidation.Error;
                    }
                }
            }
        }

        return Result.Success();
    }
}
