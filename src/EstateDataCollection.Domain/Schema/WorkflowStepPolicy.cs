using System.Text.Json.Nodes;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Domain.Schema;

/// <summary>
/// Per-schema-version activation and configuration policy for an individual workflow step.
/// </summary>
public sealed record WorkflowStepPolicy
{
    public WorkflowStepPolicy()
    {
    }

    public WorkflowStepPolicy(
        bool enabled,
        IReadOnlyList<string>? operations = null,
        IReadOnlyDictionary<string, JsonNode?>? settings = null)
    {
        Enabled = enabled;
        Operations = operations;
        Settings = settings;
    }

    /// <summary>
    /// Whether this workflow step is enabled for the schema version.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Optional list of operation names (e.g. "SubmissionDraft", "SubmissionFinalise") this step is restricted to.
    /// Null or empty permits all operations supported by the step.
    /// </summary>
    public IReadOnlyList<string>? Operations { get; init; }

    /// <summary>
    /// Optional step-specific configuration settings (e.g. dataset lists, view specs, cache TTLs).
    /// </summary>
    public IReadOnlyDictionary<string, JsonNode?>? Settings { get; init; }

    public WorkflowStepPolicy Normalise()
    {
        string[]? normalisedOps = null;
        if (Operations is { Count: > 0 })
        {
            normalisedOps = Operations
                .Where(op => !string.IsNullOrWhiteSpace(op))
                .Select(op => op.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (normalisedOps.Length == 0)
            {
                normalisedOps = null;
            }
        }

        Dictionary<string, JsonNode?>? normalisedSettings = null;
        if (Settings is { Count: > 0 })
        {
            normalisedSettings = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in Settings)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    normalisedSettings[key.Trim()] = value?.DeepClone();
                }
            }

            if (normalisedSettings.Count == 0)
            {
                normalisedSettings = null;
            }
        }

        return new WorkflowStepPolicy
        {
            Enabled = Enabled,
            Operations = normalisedOps,
            Settings = normalisedSettings
        };
    }

    public Result ValidateDefinition(string stepKey)
    {
        if (string.IsNullOrWhiteSpace(stepKey))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError("validationPolicy.steps", DomainMessages.WorkflowStepKeyCannotBeEmpty)]);
        }

        if (Operations is { Count: > 0 } && Operations.Any(string.IsNullOrWhiteSpace))
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                errors: [new ValidationError($"validationPolicy.steps.{stepKey}.operations", DomainMessages.WorkflowStepOperationCannotBeEmpty(stepKey))]);
        }

        return Result.Success();
    }
}
