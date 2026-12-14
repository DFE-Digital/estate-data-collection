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
        string? pipelineName = null,
        ContractGroupProfile? groupProfile = null,
        IReadOnlyDictionary<string, string>? scopeContext = null,
        WorkflowErrorPolicy errorPolicy = WorkflowErrorPolicy.Hard)
    {
        OperationKind = operationKind;
        Schema = schema;
        RawPayloadJson = rawPayloadJson;
        Options = options ?? new ValidationOptions();
        Policy = schema.Metadata.EffectiveValidationPolicy;
        GroupProfile = groupProfile;
        SubmissionId = submissionId;
        AmbientFixtures = ambientFixtures;
        ScopeContext = scopeContext;
        ErrorPolicy = errorPolicy;
        PipelineName = !string.IsNullOrWhiteSpace(pipelineName)
            ? pipelineName.Trim()
            : operationKind switch
            {
                WorkflowOperationKind.SubmissionDraft => PipelineNames.SubmissionDraft,
                WorkflowOperationKind.SubmissionStatus => PipelineNames.SubmissionStatus,
                WorkflowOperationKind.SchemaVerify => PipelineNames.SchemaVerify,
                _ => PipelineNames.SubmissionFinalise
            };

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
    public string PipelineName { get; }
    public IReadOnlyDictionary<string, string>? ScopeContext { get; }
    public WorkflowErrorPolicy ErrorPolicy { get; }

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

    public bool HasCriticalIssues
    {
        get { return AllIssues.Any(e => e.Severity == RuleSeverity.Critical); }
    }

    public bool HasBlockingIssues => ValidationIssuesHelper.HasIssuesAtOrAbove(AllIssues, Policy.FailOnMinimumSeverity);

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
        var blockingIssues = ValidationIssuesHelper.GetBlockingIssues(allIssuesSnapshot, Policy.FailOnMinimumSeverity);

        return new PayloadValidationReport(
            Errors: blockingIssues,
            ProcessesExecuted: processesExecuted,
            IdentifierEvaluation: IdentifierEvaluation,
            EngineTraces: engineTracesSnapshot,
            Issues: groupedIssues,
            AllIssues: allIssuesSnapshot,
            ErrorPolicy: errorPolicyOverride ?? ErrorPolicy);
    }
}
