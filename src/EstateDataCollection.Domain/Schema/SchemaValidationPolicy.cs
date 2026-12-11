using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Per-schema-version validation policy governing severity gating, optional workflow pipeline override,
/// cross-submission draft referencing behaviour, and numeric tolerance overrides.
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
    /// Optional coded workflow pipeline key override. Null resolves the global "Default" pipeline.
    /// </summary>
    public string? WorkflowPipelineKey { get; init; } = null;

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
    /// Optional per-workflow-step activation and configuration overrides keyed by step address
    /// (e.g. "cross-submission-enrichment", "reference-data-enrichment").
    /// Steps omitted from this map fall back to instance defaults and each step's DefaultEnabled.
    /// </summary>
    public IReadOnlyDictionary<string, WorkflowStepPolicy> Steps { get; init; } =
        new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase);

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

        return this with
        {
            WorkflowPipelineKey = string.IsNullOrWhiteSpace(WorkflowPipelineKey)
                ? null
                : WorkflowPipelineKey.Trim(),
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

        if (NumericToleranceOverride.HasValue && NumericToleranceOverride.Value < 0m)
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError("validationPolicy.numericToleranceOverride", DomainMessages.NumericToleranceMustBeNonNegative)]);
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
