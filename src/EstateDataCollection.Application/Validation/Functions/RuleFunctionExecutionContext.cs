using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Validation.Functions;

/// <summary>
/// Per-submission evaluation context made available to <see cref="IBuiltInRuleFunction"/> implementations
/// via <see cref="RuleFunctionScope"/> (mirroring <c>NumericToleranceScope</c>).
/// </summary>
public sealed class RuleFunctionExecutionContext
{
    public required JsonNode RootPayload { get; init; }
    public IReadOnlyDictionary<string, JsonNode?>? AmbientContext { get; init; }

    /// <summary>
    /// Typed opaque dialect-specific attachments supplied by a matching <see cref="IContractDialect"/> plugin.
    /// </summary>
    public DialectAttachmentBag? DialectAttachments { get; init; }

    public SchemaValidationPolicy? ValidationPolicy { get; init; }

    /// <summary>
    /// True during live API draft/finalise evaluation (server UTC clock governs <c>submissionDate()</c>);
    /// false during offline <c>SchemaVerify</c> / fixture verification (fixture timestamps may be used).
    /// </summary>
    public bool IsLiveSubmission { get; init; }

    /// <summary>
    /// Optional effective ISO 8601 date (<c>yyyy-MM-dd</c>) set by a dialect context initializer
    /// and consumed by <c>submissionDate()</c> / <c>yearsAgo()</c>.
    /// </summary>
    public string? EffectiveSubmissionDate { get; set; }

    /// <summary>
    /// Extra root-level bindings contributed by <see cref="IRuleFunctionContextInitializer"/> implementations
    /// and merged into expression activations.
    /// </summary>
    public Dictionary<string, object?> ExtraBindings { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Pre-indexed per-submission lookup structures keyed by initializer identifier.
    /// </summary>
    public Dictionary<string, object> State { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Current entity ID being evaluated during entity-scoped rule passes.
    /// </summary>
    public string? CurrentEntityId { get; set; }

    /// <summary>
    /// Current question ID being evaluated during entity-scoped rule passes.
    /// </summary>
    public string? CurrentQuestionId { get; set; }

    /// <summary>
    /// Clean, unpolluted JSON target node for the rule currently being evaluated, without merged root or ambient properties.
    /// </summary>
    public JsonNode? CurrentTargetNode { get; set; }

    /// <summary>
    /// Enclosing parent JSON object for the rule currently being evaluated.
    /// </summary>
    public JsonNode? CurrentEnclosingParent { get; set; }

    /// <summary>
    /// Optional focused child object when a rule path drills into a nested object property.
    /// </summary>
    public JsonNode? CurrentChildFocusNode { get; set; }

    /// <summary>
    /// Ancestor chain from outermost root down to the immediate parent for the rule currently being evaluated.
    /// </summary>
    public IReadOnlyList<JsonNode>? CurrentAncestors { get; set; }

    /// <summary>
    /// Positional array index (<c>$index</c>) for the rule target currently being evaluated, when inside an array.
    /// </summary>
    public int? CurrentIndex { get; set; }

    /// <summary>
    /// Optional target context enrichers active for the current validation run.
    /// </summary>
    public IReadOnlyList<Application.Abstraction.Validation.IRuleContextEnricher>? TargetEnrichers { get; init; }

    /// <summary>
    /// Validation-scoped cancellation token (incorporating request cancellation and overall budget).
    /// </summary>
    public CancellationToken EvaluationCancellationToken { get; init; }

    /// <summary>
    /// Cached CLR conversion of <see cref="RootPayload"/> shared across all rule evaluations in this pass
    /// to avoid repeated deep-cloning/conversion of large submission documents.
    /// </summary>
    public object? CachedRootClr { get; set; }

    /// <summary>
    /// Cached CLR conversion of <see cref="AmbientContext"/> entries shared across all rule evaluations in this pass.
    /// </summary>
    public Dictionary<string, object?>? CachedAmbientClr { get; set; }

    /// <summary>
    /// When true, expression engines bind <c>this</c>/<c>self</c> cleanly to <see cref="CurrentTargetNode"/>
    /// without polluting it with merged root or ambient properties. Set by dialect context initializers.
    /// </summary>
    public bool UseCleanTargetBindings { get; set; }

    /// <summary>
    /// Names of entries in <see cref="ExtraBindings"/> that alias the root payload and can reuse
    /// the per-submission cached engine root value.
    /// </summary>
    public HashSet<string> RootAliasBindingKeys { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Names of entries in <see cref="ExtraBindings"/> that are immutable per contract and safe to cache
    /// across submissions.
    /// </summary>
    public HashSet<string> SharedCachedBindingKeys { get; } = new(StringComparer.Ordinal);

    public bool TryGetState<T>(string key, out T? value) where T : class
    {
        if (State.TryGetValue(key, out var raw) && raw is T typed)
        {
            value = typed;
            return true;
        }

        value = null;
        return false;
    }

    public T GetRequiredState<T>(string key) where T : class
    {
        if (TryGetState<T>(key, out var typed) && typed is not null)
        {
            return typed;
        }

        throw new InvalidOperationException($"Rule function context state '{key}' was not initialised.");
    }
}

/// <summary>
/// Thread-safe <see cref="AsyncLocal{T}"/> ambient execution scope for <see cref="RuleFunctionExecutionContext"/>.
/// </summary>
public static class RuleFunctionScope
{
    private static readonly AsyncLocal<RuleFunctionExecutionContext?> CurrentScope = new();

    public static RuleFunctionExecutionContext? Current => CurrentScope.Value;

    public static IDisposable Push(RuleFunctionExecutionContext? context)
    {
        var previous = CurrentScope.Value;
        CurrentScope.Value = context;
        return new ScopeGuard(previous);
    }

    private sealed class ScopeGuard(RuleFunctionExecutionContext? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CurrentScope.Value = previous;
        }
    }
}
