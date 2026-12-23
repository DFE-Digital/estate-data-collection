using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Helpers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Workflow.Engine.Contexts;

/// <summary>
/// Pipeline-agnostic execution context holding shared orchestration state, typed <see cref="IWorkflowContextItem"/>
/// bags, issues, step outcomes, and execution traces (ADR 0028, ADR 0031).
/// Schema-backed payload pipelines attach <see cref="SchemaContextItem"/>, <see cref="PayloadContextItem"/>,
/// <see cref="SubmissionFlowContextItem"/>, and <see cref="AmbientRuleContextItem"/>; non-payload pipelines
/// construct contexts via <see cref="Create"/> with only the items they require.
/// </summary>
public sealed class WorkflowContext : IAsyncDisposable
{
    private readonly Dictionary<Type, IWorkflowContextItem> _contextItems = [];
    private bool _disposed;

    public WorkflowContext(
        WorkflowOperationKind operationKind,
        ResolvedSchema schema,
        string rawPayloadJson,
        ValidationOptions? options = null,
        Guid? submissionId = null,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures = null,
        string? pipelineName = null,
        ContractGroupProfile? groupProfile = null,
        IReadOnlyDictionary<string, string>? scopeContext = null,
        WorkflowErrorPolicy errorPolicy = WorkflowErrorPolicy.Hard)
        : this(
            pipelineName: pipelineName,
            operationKind: operationKind,
            options: options,
            groupProfile: groupProfile,
            scopeContext: scopeContext,
            errorPolicy: errorPolicy,
            failOnMinimumSeverity: schema.Metadata.EffectiveValidationPolicy.FailOnMinimumSeverity)
    {
        ArgumentNullException.ThrowIfNull(schema);

        SetItem(new SchemaContextItem(schema, schema.Metadata.EffectiveValidationPolicy, schema.Metadata.FilePolicy));
        SetItem(new PayloadContextItem(rawPayloadJson));
        SetItem(new SubmissionFlowContextItem(submissionId, IsDraftUpdate));
        SetItem(new AmbientRuleContextItem(ambientFixtures: ambientFixtures));
    }

    private WorkflowContext(
        string? pipelineName,
        WorkflowOperationKind operationKind,
        ValidationOptions? options,
        ContractGroupProfile? groupProfile,
        IReadOnlyDictionary<string, string>? scopeContext,
        WorkflowErrorPolicy errorPolicy,
        RuleSeverity failOnMinimumSeverity)
    {
        if (string.IsNullOrWhiteSpace(pipelineName))
        {
            PipelineName = string.Empty;
            SetItem(NullPipelineContextItem.Instance);
        }
        else
        {
            PipelineName = pipelineName.Trim();
        }

        OperationKind = operationKind;
        Options = options ?? new ValidationOptions();
        GroupProfile = groupProfile;
        ScopeContext = scopeContext;
        ErrorPolicy = errorPolicy;
        EffectiveFailOnMinimumSeverity = failOnMinimumSeverity;
    }

    /// <summary>
    /// Creates a pipeline-agnostic <see cref="WorkflowContext"/> seeded purely with typed
    /// <see cref="IWorkflowContextItem"/> instances (ADR 0031).
    /// When <paramref name="pipelineName"/> is omitted or blank, <see cref="NullPipelineContextItem.Instance"/>
    /// is attached so downstream consumers can fail deterministically or continue when given an explicit definition.
    /// </summary>
    public static WorkflowContext Create(
        string? pipelineName,
        WorkflowOperationKind operationKind,
        ValidationOptions? options = null,
        ContractGroupProfile? groupProfile = null,
        IReadOnlyDictionary<string, string>? scopeContext = null,
        WorkflowErrorPolicy errorPolicy = WorkflowErrorPolicy.Hard,
        RuleSeverity failOnMinimumSeverity = RuleSeverity.Error,
        IEnumerable<IWorkflowContextItem>? items = null,
        Guid? submissionId = null)
    {
        var context = new WorkflowContext(
            pipelineName: pipelineName,
            operationKind: operationKind,
            options: options,
            groupProfile: groupProfile,
            scopeContext: scopeContext,
            errorPolicy: errorPolicy,
            failOnMinimumSeverity: failOnMinimumSeverity);

        if (items is not null)
        {
            foreach (var item in items)
            {
                if (item is not null)
                {
                    context.SetItem(item);
                }
            }
        }

        if (submissionId.HasValue && !context.TryGetItem<SubmissionFlowContextItem>(out _))
        {
            context.SetItem(new SubmissionFlowContextItem(
                submissionId,
                operationKind == WorkflowOperationKind.SubmissionDraft));
        }

        return context;
    }

    public WorkflowOperationKind OperationKind { get; }
    public ValidationOptions Options { get; }
    public ContractGroupProfile? GroupProfile { get; }
    public string PipelineName { get; }
    public IReadOnlyDictionary<string, string>? ScopeContext { get; }
    public WorkflowErrorPolicy ErrorPolicy { get; }

    /// <summary>
    /// Resolved schema contract from <see cref="SchemaContextItem"/>.
    /// Throws <see cref="InvalidOperationException"/> when accessed on a schema-less pipeline;
    /// use <see cref="TryGetSchema"/> when schema presence is optional.
    /// </summary>
    public ResolvedSchema Schema => GetRequiredItem<SchemaContextItem>().Schema;

    public bool TryGetSchema([NotNullWhen(true)] out ResolvedSchema? schema)
    {
        if (TryGetItem<SchemaContextItem>(out var schemaItem))
        {
            schema = schemaItem.Schema;
            return true;
        }

        schema = null;
        return false;
    }

    public string RawPayloadJson => GetItem<PayloadContextItem>()?.RawPayloadJson ?? string.Empty;

    public SchemaValidationPolicy Policy => GetItem<SchemaContextItem>()?.Policy ?? SchemaValidationPolicy.Default;

    public RuleSeverity EffectiveFailOnMinimumSeverity =>
        TryGetItem<SchemaContextItem>(out var schemaItem)
            ? schemaItem.Policy.FailOnMinimumSeverity
            : field;

    public Guid? SubmissionId => GetItem<SubmissionFlowContextItem>()?.SubmissionId;

    public IReadOnlyDictionary<string, JsonNode?>? AmbientFixtures =>
        GetItem<AmbientRuleContextItem>()?.AmbientFixtures;

    public Dictionary<string, JsonNode?> AmbientContext
    {
        get
        {
            if (!TryGetItem<AmbientRuleContextItem>(out var ambientItem))
            {
                ambientItem = new AmbientRuleContextItem();
                SetItem(ambientItem);
            }

            return ambientItem.AmbientContext;
        }
    }

    public bool IsDraftUpdate => OperationKind == WorkflowOperationKind.SubmissionDraft;

    public double EffectiveNumericTolerance
    {
        get
        {
            if (Policy.NumericToleranceOverride is { } schemaOverride)
            {
                return (double)schemaOverride;
            }

            if (Options.CurrencyRoundingTolerance is { } currencyTolerance)
            {
                return (double)currencyTolerance;
            }

            return Options.FloatArtifactEpsilon;
        }
    }

    public PayloadIdentifierExtractor.ExtractionEvaluation? IdentifierEvaluation
    {
        get => GetItem<IdentifierContextItem>()?.Evaluation;
        set
        {
            if (value is null)
            {
                _contextItems.Remove(typeof(IdentifierContextItem));
            }
            else
            {
                SetItem(new IdentifierContextItem(value));
            }
        }
    }

    public SubmissionIdentifier? ExtractedIdentifier => IdentifierEvaluation?.Identifier;

    public List<ValidationError> AllIssues { get; } = [];

    public List<ValidationEngineTrace> EngineTraces { get; } = [];

    public Dictionary<string, WorkflowStepOutcome> StepOutcomes { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, TimeSpan> StepDurations { get; } = new(StringComparer.OrdinalIgnoreCase);

    public long StartedTimestamp { get; private set; }

    public long CompletedTimestamp { get; private set; }

    public bool IsCompleted => CompletedTimestamp > 0;

    public TimeSpan Elapsed => StartedTimestamp > 0
        ? CompletedTimestamp > 0
            ? Stopwatch.GetElapsedTime(StartedTimestamp, CompletedTimestamp)
            : Stopwatch.GetElapsedTime(StartedTimestamp)
        : TimeSpan.Zero;

    internal void MarkStarted(long timestamp)
    {
        if (IsCompleted || StartedTimestamp > 0)
        {
            throw new InvalidOperationException(
                "WorkflowContext has already been executed or is currently running and cannot be reused.");
        }

        StartedTimestamp = timestamp;
    }

    internal void MarkCompleted()
    {
        if (StartedTimestamp > 0 && CompletedTimestamp == 0)
        {
            CompletedTimestamp = Stopwatch.GetTimestamp();
        }
    }

    public void SetItem<T>(T item) where T : class, IWorkflowContextItem
    {
        ArgumentNullException.ThrowIfNull(item);
        _contextItems[item.GetType()] = item;
    }

    public void SetItem(IWorkflowContextItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _contextItems[item.GetType()] = item;
    }

    public bool TryGetItem<T>([NotNullWhen(true)] out T? item) where T : class, IWorkflowContextItem
    {
        if (_contextItems.TryGetValue(typeof(T), out var raw) && raw is T typed)
        {
            item = typed;
            return true;
        }

        var fallback = _contextItems.Values.OfType<T>().FirstOrDefault();
        if (fallback is not null)
        {
            item = fallback;
            return true;
        }

        item = null;
        return false;
    }

    public T? GetItem<T>() where T : class, IWorkflowContextItem
    {
        return TryGetItem<T>(out var item) ? item : null;
    }

    public T GetRequiredItem<T>() where T : class, IWorkflowContextItem
    {
        return TryGetItem<T>(out var item)
            ? item
            : throw new InvalidOperationException(
                $"Required workflow context item '{typeof(T).Name}' was not present on WorkflowContext.");
    }

    public bool HasCriticalIssues => AllIssues.Any(e => e.Severity == RuleSeverity.Critical);

    public bool HasBlockingIssues => ValidationIssuesHelper.HasIssuesAtOrAbove(AllIssues, EffectiveFailOnMinimumSeverity);

    public bool HasStepFailed(string stepId)
    {
        return StepOutcomes.TryGetValue(stepId, out var outcome) && !outcome.Succeeded;
    }

    public PayloadValidationReport BuildReport(
        IReadOnlyList<SubmissionProcessExecution> processesExecuted,
        WorkflowErrorPolicy? errorPolicyOverride = null)
    {
        var allIssuesSnapshot = AllIssues.ToArray();
        var engineTracesSnapshot = EngineTraces.ToArray();
        var groupedIssues = ValidationIssuesHelper.GroupBySeverity(allIssuesSnapshot);
        var blockingIssues = ValidationIssuesHelper.GetBlockingIssues(allIssuesSnapshot, EffectiveFailOnMinimumSeverity);

        return new PayloadValidationReport(
            Errors: blockingIssues,
            ProcessesExecuted: processesExecuted,
            IdentifierEvaluation: IdentifierEvaluation,
            EngineTraces: engineTracesSnapshot,
            Issues: groupedIssues,
            AllIssues: allIssuesSnapshot,
            ErrorPolicy: errorPolicyOverride ?? ErrorPolicy);
    }

    public WorkflowExecutionResult BuildExecutionResult(
        IWorkflowInfoState state,
        IReadOnlyList<SubmissionProcessExecution> processesExecuted,
        WorkflowErrorPolicy? errorPolicyOverride = null,
        Domain.Workflow.WorkflowSuspensionBookmark? persistedBookmark = null,
        string? pipelineNameOverride = null)
    {
        ArgumentNullException.ThrowIfNull(state);

        var allIssuesSnapshot = AllIssues.ToArray();
        var engineTracesSnapshot = EngineTraces.ToArray();
        var blockingIssues = ValidationIssuesHelper.GetBlockingIssues(allIssuesSnapshot, EffectiveFailOnMinimumSeverity);
        var effectivePipelineName = !string.IsNullOrWhiteSpace(pipelineNameOverride)
            ? pipelineNameOverride.Trim()
            : PipelineName;

        return new WorkflowExecutionResult(
            PipelineName: effectivePipelineName,
            State: state,
            Context: this,
            ProcessesExecuted: processesExecuted,
            AllIssues: allIssuesSnapshot,
            BlockingIssues: blockingIssues,
            EngineTraces: engineTracesSnapshot,
            ErrorPolicy: errorPolicyOverride ?? ErrorPolicy,
            PersistedBookmark: persistedBookmark);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var item in _contextItems.Values)
        {
            if (item is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync();
            }
            else if (item is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
