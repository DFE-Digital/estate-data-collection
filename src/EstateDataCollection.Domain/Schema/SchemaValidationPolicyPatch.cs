using System.Text.Json.Nodes;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Partial per-section override patch for <see cref="SchemaValidationPolicy"/>, allowing UI/API callers
/// to override individual contract-controlled policy domains (validation/severity, draft merge,
/// workflow steps, server envelope, dialect options) while preserving untouched sections defined in
/// ODCS YAML <c>customProperties</c> or existing <see cref="SchemaMetadata"/>.
/// </summary>
public sealed record SchemaValidationPolicyPatch
{
    public bool HasCoreOverride { get; init; }
    public RuleSeverity? FailOnMinimumSeverity { get; init; }
    public CrossSubmissionDraftPolicy? CrossSubmissionDraftPolicy { get; init; }
    public decimal? NumericToleranceOverride { get; init; }

    public bool HasDraftMergeOverride { get; init; }
    public DraftMergeStrategy? DraftMergeStrategy { get; init; }
    public IReadOnlyList<KeyedArrayMergeRule>? KeyedArrayMergeRules { get; init; }

    public bool HasServerEnvelopeOverride { get; init; }
    public ServerEnvelopePolicy? ServerEnvelope { get; init; }

    public bool HasWorkflowStepsOverride { get; init; }
    public IReadOnlyDictionary<string, WorkflowStepPolicy>? Steps { get; init; }

    public bool HasDialectOptionsOverride { get; init; }
    public IReadOnlyDictionary<string, JsonNode?>? DialectOptions { get; init; }

    public bool HasAnyOverride =>
        HasCoreOverride ||
        HasDraftMergeOverride ||
        HasServerEnvelopeOverride ||
        HasWorkflowStepsOverride ||
        HasDialectOptionsOverride;

    /// <summary>
    /// Merges all explicitly overridden policy sections onto <paramref name="basePolicy"/>,
    /// leaving non-overridden sections intact from <paramref name="basePolicy"/>.
    /// </summary>
    public SchemaValidationPolicy? ApplyTo(SchemaValidationPolicy? basePolicy)
    {
        if (!HasAnyOverride)
        {
            return basePolicy;
        }

        var baseline = basePolicy ?? SchemaValidationPolicy.Default;

        return new SchemaValidationPolicy
        {
            FailOnMinimumSeverity = HasCoreOverride
                ? FailOnMinimumSeverity ?? RuleSeverity.Error
                : baseline.FailOnMinimumSeverity,
            CrossSubmissionDraftPolicy = HasCoreOverride
                ? CrossSubmissionDraftPolicy ?? Domain.Schema.CrossSubmissionDraftPolicy.WarnOnDraftReferences
                : baseline.CrossSubmissionDraftPolicy,
            NumericToleranceOverride = HasCoreOverride
                ? NumericToleranceOverride
                : baseline.NumericToleranceOverride,
            DraftMergeStrategy = HasDraftMergeOverride
                ? DraftMergeStrategy ?? Domain.Schema.DraftMergeStrategy.Rfc7396
                : baseline.DraftMergeStrategy,
            KeyedArrayMergeRules = HasDraftMergeOverride
                ? KeyedArrayMergeRules
                : baseline.KeyedArrayMergeRules,
            ServerEnvelope = HasServerEnvelopeOverride
                ? ServerEnvelope
                : baseline.ServerEnvelope,
            Steps = HasWorkflowStepsOverride
                ? Steps ?? new Dictionary<string, WorkflowStepPolicy>(StringComparer.OrdinalIgnoreCase)
                : baseline.Steps,
            DialectOptions = HasDialectOptionsOverride
                ? DialectOptions
                : baseline.DialectOptions
        }.Normalise();
    }

    public Result ValidateDefinition()
    {
        if (!HasAnyOverride)
        {
            return Result.Success();
        }

        return ApplyTo(null)!.ValidateDefinition();
    }
}
