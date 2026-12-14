using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Models;
using EstateDataCollection.Application.Models.Contracts;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Validators.Workflow.ContextItems;
using EstateDataCollection.Common.Helpers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Validators.Workflow;

public sealed class WorkflowContext
{
    private readonly Dictionary<Type, IWorkflowContextItem> _contextItems = [];

    public WorkflowContext(
        WorkflowOperationKind operationKind,
        ResolvedSchema schema,
        string rawPayloadJson,
        ValidationOptions? options = null,
        Guid? submissionId = null,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures = null,
        string? pipelineKey = null,
        ContractGroupProfile? groupProfile = null)
    {
        OperationKind = operationKind;
        Schema = schema;
        RawPayloadJson = rawPayloadJson;
        Options = options ?? new ValidationOptions();
        Policy = schema.Metadata.EffectiveValidationPolicy;
        GroupProfile = groupProfile;
        SubmissionId = submissionId;
        AmbientFixtures = ambientFixtures;
        PipelineKey = !string.IsNullOrWhiteSpace(pipelineKey)
            ? pipelineKey.Trim()
            : !string.IsNullOrWhiteSpace(Policy.WorkflowPipelineKey)
                ? Policy.WorkflowPipelineKey.Trim()
                : WorkflowDefinition.DefaultPipelineKey;

        SetItem(new PayloadContextItem(rawPayloadJson));
        SetItem(new SubmissionFlowContextItem(submissionId, IsDraftUpdate));
    }

    public WorkflowOperationKind OperationKind { get; }
    public ResolvedSchema Schema { get; }
    public string RawPayloadJson { get; }
    public ValidationOptions Options { get; }
    public SchemaValidationPolicy Policy { get; }
    public ContractGroupProfile? GroupProfile { get; }
    public Guid? SubmissionId { get; }
    public IReadOnlyDictionary<string, JsonNode?>? AmbientFixtures { get; }
    public string PipelineKey { get; }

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

    public Dictionary<string, JsonNode?> AmbientContext { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, object?> Items { get; } = new(StringComparer.Ordinal);

    public List<ValidationError> AllIssues { get; } = [];

    public List<ValidationEngineTrace> EngineTraces { get; } = [];

    public Dictionary<string, WorkflowStepOutcome> StepOutcomes { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, TimeSpan> StepDurations { get; } = new(StringComparer.OrdinalIgnoreCase);

    public long StartedTimestamp { get; private set; }

    public TimeSpan Elapsed => StartedTimestamp > 0
        ? Stopwatch.GetElapsedTime(StartedTimestamp)
        : TimeSpan.Zero;

    internal void MarkStarted(long timestamp)
    {
        StartedTimestamp = timestamp;
    }

    public void SetItem<T>(T item) where T : class, IWorkflowContextItem
    {
        ArgumentNullException.ThrowIfNull(item);
        _contextItems[typeof(T)] = item;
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

    public bool HasCriticalIssues
    {
        get { return AllIssues.Any(e => e.Severity == RuleSeverity.Critical); }
    }

    public bool HasBlockingIssues => ValidationIssuesHelper.HasIssuesAtOrAbove(AllIssues, Policy.FailOnMinimumSeverity);

    public bool HasStepFailed(string stepId)
    {
        return StepOutcomes.TryGetValue(stepId, out var outcome) && !outcome.Succeeded;
    }

    public PayloadValidationReport BuildReport(IReadOnlyList<SubmissionProcessExecution> processesExecuted)
    {
        var groupedIssues = ValidationIssuesHelper.GroupBySeverity(AllIssues);
        var blockingIssues = ValidationIssuesHelper.GetBlockingIssues(AllIssues, Policy.FailOnMinimumSeverity);

        return new PayloadValidationReport(
            Errors: blockingIssues,
            ProcessesExecuted: processesExecuted,
            IdentifierEvaluation: IdentifierEvaluation,
            EngineTraces: EngineTraces,
            Issues: groupedIssues,
            AllIssues: AllIssues);
    }
}
