using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Application.Validators.Workflow.ContextItems;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Cde;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Validators.Workflow.Steps;

/// <summary>
/// Opt-in workflow step that queries configured Common Data Environment (CDE) tabular views
/// via <see cref="ICdeViewProvider"/> (or offline <c>ambientFixtures.cde</c>), stores typed metadata in
/// <see cref="CdeViewResultsContextItem"/>, and projects filtered rows into <c>ambient.cde.&lt;alias&gt;</c>
/// for quality rule evaluation (ADR 0028, ADR 0030).
/// </summary>
public sealed class CdeViewEnrichmentWorkflowStep(
    ICdeViewProvider cdeViewProvider,
    IOptions<CdeViewOptions>? cdeViewOptions = null,
    CdeViewEnrichmentInstrumentation? instrumentation = null
) : WorkflowStepBase
{
    public const string Address = "cde-view-enrichment";
    public const string ViewsSettingKey = "views";

    private readonly ICdeViewProvider _cdeViewProvider =
        cdeViewProvider ?? throw new ArgumentNullException(nameof(cdeViewProvider));
    private readonly CdeViewOptions _options = cdeViewOptions?.Value ?? new CdeViewOptions();
    private readonly CdeViewEnrichmentInstrumentation _instrumentation =
        instrumentation ?? new CdeViewEnrichmentInstrumentation(NullLogger<CdeViewEnrichmentWorkflowStep>.Instance);

    public override string StepName => Address;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.CdeViewEnrichment;

    public override WorkflowEngineDescriptor EngineDescriptor =>
        new(
            Address,
            WorkflowMessages.CdeViewDisplayName,
            ValidationEngineKinds.ContextEnrichment,
            WorkflowMessages.CdeViewDescription);

    public override StepRunDecision CanRun(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext)
    {
        var baseDecision = base.CanRun(context, stepContext);
        if (!baseDecision.Allowed)
        {
            return baseDecision;
        }

        var hasViewSettings = stepContext.SchemaStepPolicy?.Settings is { Count: > 0 } settings &&
                              settings.TryGetValue(ViewsSettingKey, out var rawViews) &&
                              rawViews is JsonArray { Count: > 0 };
        var hasFixtures = TryExtractFixtureCdeData(context.AmbientFixtures, out _);

        if (!hasViewSettings && !hasFixtures)
        {
            return StepRunDecision.Skip(WorkflowMessages.CdeViewNoViewsConfigured);
        }

        return StepRunDecision.Allow();
    }

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var swStart = Stopwatch.GetTimestamp();

        var parsedSpecsResult = ParseQuerySpecs(stepContext.SchemaStepPolicy?.Settings);
        if (parsedSpecsResult.IsFailure)
        {
            RecordFailureTrace(context, stepContext, swStart, parsedSpecsResult.Error.Description ?? parsedSpecsResult.Error.Code);
            return parsedSpecsResult.Error;
        }

        var specs = parsedSpecsResult.Value;
        TryExtractFixtureCdeData(context.AmbientFixtures, out var fixtureCdeObj);

        var stepResult = await SubmissionExecutionScope.StepAsync(
            ProcessDescriptor,
            async () =>
            {
                var ambientCde = new JsonObject();
                var loadedByAlias = new Dictionary<string, CdeViewLoadedDataset>(StringComparer.OrdinalIgnoreCase);
                var fixtureAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var totalRows = 0;
                var skippedCount = 0;
                var issueCount = 0;

                // 1. Seed offline / dry-run fixtures if present
                if (fixtureCdeObj is not null)
                {
                    foreach (var (alias, node) in fixtureCdeObj)
                    {
                        if (string.IsNullOrWhiteSpace(alias))
                        {
                            continue;
                        }

                        var trimmedAlias = alias.Trim();
                        fixtureAliases.Add(trimmedAlias);
                        SetAmbientAlias(ambientCde, trimmedAlias, node?.DeepClone());

                        var rowCount = node is JsonArray arr ? arr.Count : (node is not null ? 1 : 0);
                        totalRows += rowCount;
                        loadedByAlias[trimmedAlias] = new CdeViewLoadedDataset(
                            Alias: trimmedAlias,
                            ViewAddress: $"fixture:{trimmedAlias}",
                            Status: rowCount > 0 ? CdeViewResponseStatus.Found : CdeViewResponseStatus.Empty,
                            Columns: [],
                            RowCount: rowCount,
                            WasTruncated: false,
                            Rows: []);
                    }
                }

                // 2. Execute each configured CDE view query spec
                var payloadRoot = ResolvePayloadRoot(context);
                var maxRows = Math.Max(1, _options.MaxMaterializedRows);

                foreach (var spec in specs)
                {
                    var resolvedFilters = ResolveFilters(spec.Filters, context, payloadRoot);
                    var request = new CdeViewQueryRequest(
                        ViewAddress: spec.ViewAddress,
                        ResolvedFilters: resolvedFilters,
                        ColumnMapping: spec.Mapping,
                        CacheSeconds: spec.CacheSeconds ?? _options.DefaultCacheSeconds);

                    var queryResult = await _cdeViewProvider.QueryViewAsync(request, cancellationToken);
                    if (queryResult.IsFailure)
                    {
                        var reason = queryResult.Error.Description ?? queryResult.Error.Code;
                        HandleUnavailable(
                            context,
                            stepContext,
                            spec,
                            CdeViewResponseStatus.Unavailable,
                            reason,
                            hasFixtureFallback: fixtureAliases.Contains(spec.Alias),
                            ref skippedCount,
                            ref issueCount);
                        continue;
                    }

                    await using var response = queryResult.Value;
                    if (response.Status is CdeViewResponseStatus.Unconfigured or CdeViewResponseStatus.Unavailable)
                    {
                        var reason = response.Message ?? WorkflowMessages.CdeViewProviderUnconfigured;
                        HandleUnavailable(
                            context,
                            stepContext,
                            spec,
                            response.Status,
                            reason,
                            hasFixtureFallback: fixtureAliases.Contains(spec.Alias),
                            ref skippedCount,
                            ref issueCount);
                        continue;
                    }

                    var rows = new List<IReadOnlyDictionary<string, object?>>();
                    var jsonRows = new JsonArray();
                    var wasTruncated = false;
                    var columns = response.Dataset?.Columns ?? [];

                    if (response.Dataset is not null)
                    {
                        await foreach (var row in response.Dataset.ReadRowsAsync(cancellationToken))
                        {
                            if (rows.Count >= maxRows)
                            {
                                wasTruncated = true;
                                _instrumentation.ViewRowLimitExceeded(
                                    spec.ViewAddress,
                                    spec.Alias,
                                    maxRows,
                                    stepContext.RuntimeAddress);
                                break;
                            }

                            rows.Add(row);
                            jsonRows.Add(RowToJsonObject(row));
                        }
                    }

                    totalRows += rows.Count;
                    SetAmbientAlias(ambientCde, spec.Alias, jsonRows);
                    loadedByAlias[spec.Alias] = new CdeViewLoadedDataset(
                        Alias: spec.Alias,
                        ViewAddress: spec.ViewAddress,
                        Status: rows.Count > 0 ? CdeViewResponseStatus.Found : CdeViewResponseStatus.Empty,
                        Columns: columns,
                        RowCount: rows.Count,
                        WasTruncated: wasTruncated,
                        Rows: rows);
                }

                context.SetItem(new CdeViewResultsContextItem(loadedByAlias));
                InjectCdeAmbient(context, ambientCde);

                return Result<CdeEnrichmentSummary>.Success(
                    new CdeEnrichmentSummary(loadedByAlias.Count, totalRows, skippedCount, issueCount));
            },
            eval => new ProcessStepDetails(
                Outcome: eval.IssueCount > 0
                    ? SubmissionProcessOutcome.ValidationErrorsFound
                    : SubmissionProcessOutcome.Succeeded,
                ItemCount: eval.ViewCount,
                Summary: WorkflowMessages.LoadedCdeViewsSummary(eval.ViewCount, eval.TotalRows, eval.SkippedCount)),
            err => new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Failed,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code));

        var elapsedMs = (long)Stopwatch.GetElapsedTime(swStart).TotalMilliseconds;

        if (stepResult.IsFailure)
        {
            RecordFailureTrace(context, stepContext, swStart, stepResult.Error.Description ?? stepResult.Error.Code);
            return stepResult.Error;
        }

        var summary = stepResult.Value;
        var summaryText = WorkflowMessages.LoadedCdeViewsSummary(summary.ViewCount, summary.TotalRows, summary.SkippedCount);
        var hasBlocking = context.AllIssues.Any(i =>
            string.Equals(i.EngineId, StepId, StringComparison.OrdinalIgnoreCase) &&
            i.Severity.IsAtOrAbove(context.Policy.FailOnMinimumSeverity));

        context.EngineTraces.Add(new ValidationEngineTrace(
            Descriptor: EngineDescriptor,
            Outcome: summary.IssueCount > 0 && hasBlocking
                ? SubmissionProcessOutcome.ValidationErrorsFound
                : SubmissionProcessOutcome.Succeeded,
            ItemsEvaluated: summary.ViewCount,
            ViolationCount: summary.IssueCount,
            DurationMs: elapsedMs,
            Summary: summaryText,
            RuntimeAddress: stepContext.RuntimeAddress));

        return new WorkflowStepOutcome(Succeeded: !hasBlocking, Summary: summaryText);
    }

    private void HandleUnavailable(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CdeViewQuerySpec spec,
        CdeViewResponseStatus status,
        string reason,
        bool hasFixtureFallback,
        ref int skippedCount,
        ref int issueCount)
    {
        if (hasFixtureFallback && status == CdeViewResponseStatus.Unconfigured)
        {
            return;
        }

        _instrumentation.ViewUnavailableOrUnconfigured(
            spec.ViewAddress,
            spec.Alias,
            status,
            stepContext.RuntimeAddress,
            reason);

        switch (spec.OnUnavailable)
        {
            case CdeViewUnavailablePolicy.Warn:
                issueCount++;
                context.AllIssues.Add(new ValidationError(
                    PropertyPath: $"ambient.cde.{spec.Alias}",
                    Message: WorkflowMessages.CdeViewUnavailableMessage(spec.Alias, spec.ViewAddress, reason),
                    RuleId: $"CdeView.Unavailable.{spec.Alias}",
                    Severity: RuleSeverity.Warning,
                    Action: "highlight_issue",
                    EngineId: StepId));
                skippedCount++;
                break;

            case CdeViewUnavailablePolicy.Fail:
                issueCount++;
                context.AllIssues.Add(new ValidationError(
                    PropertyPath: $"ambient.cde.{spec.Alias}",
                    Message: WorkflowMessages.CdeViewUnavailableMessage(spec.Alias, spec.ViewAddress, reason),
                    RuleId: $"CdeView.Unavailable.{spec.Alias}",
                    Severity: RuleSeverity.Error,
                    Action: "reject_submission",
                    EngineId: StepId));
                skippedCount++;
                break;

            case CdeViewUnavailablePolicy.Skip:
            default:
                skippedCount++;
                break;
        }
    }

    private static Result<IReadOnlyList<CdeViewQuerySpec>> ParseQuerySpecs(
        IReadOnlyDictionary<string, JsonNode?>? settings)
    {
        if (settings is null || !settings.TryGetValue(ViewsSettingKey, out var rawViews) || rawViews is null)
        {
            return Result<IReadOnlyList<CdeViewQuerySpec>>.Success([]);
        }

        if (rawViews is not JsonArray viewsArray)
        {
            return Error.Validation(
                ErrorCodes.SchemaVerificationFailed,
                WorkflowMessages.CdeViewInvalidQuerySpec("'views' must be a JSON array."));
        }

        var specs = new List<CdeViewQuerySpec>(viewsArray.Count);
        for (var i = 0; i < viewsArray.Count; i++)
        {
            if (viewsArray[i] is not JsonObject obj)
            {
                return Error.Validation(
                    ErrorCodes.SchemaVerificationFailed,
                    WorkflowMessages.CdeViewInvalidQuerySpec($"views[{i}] must be an object."));
            }

            var alias = ReadStringProperty(obj, "alias");
            var viewAddress = ReadStringProperty(obj, "viewAddress");
            if (string.IsNullOrWhiteSpace(alias) || string.IsNullOrWhiteSpace(viewAddress))
            {
                return Error.Validation(
                    ErrorCodes.SchemaVerificationFailed,
                    WorkflowMessages.CdeViewInvalidQuerySpec($"views[{i}] requires non-empty 'alias' and 'viewAddress'."));
            }

            var onUnavailable = CdeViewUnavailablePolicy.Skip;
            var rawOnUnavailable = ReadStringProperty(obj, "onUnavailable");
            if (!string.IsNullOrWhiteSpace(rawOnUnavailable) &&
                !Enum.TryParse(rawOnUnavailable, ignoreCase: true, out onUnavailable))
            {
                return Error.Validation(
                    ErrorCodes.SchemaVerificationFailed,
                    WorkflowMessages.CdeViewInvalidQuerySpec($"views[{i}].onUnavailable '{rawOnUnavailable}' is not valid (expected Skip, Warn, or Fail)."));
            }

            int? cacheSeconds = null;
            if (TryGetPropertyIgnoreCase(obj, "cacheSeconds", out var cacheNode) && cacheNode is JsonValue cacheVal)
            {
                if (cacheVal.TryGetValue<int>(out var parsedInt))
                {
                    cacheSeconds = parsedInt;
                }
            }

            specs.Add(new CdeViewQuerySpec
            {
                Alias = alias.Trim(),
                ViewAddress = viewAddress.Trim(),
                Filters = ReadStringDictionary(obj, "filters"),
                Mapping = ReadStringDictionary(obj, "mapping"),
                CacheSeconds = cacheSeconds,
                OnUnavailable = onUnavailable
            });
        }

        return Result<IReadOnlyList<CdeViewQuerySpec>>.Success(specs);
    }

    private static IReadOnlyDictionary<string, string>? ResolveFilters(
        IReadOnlyDictionary<string, string>? filterTemplates,
        WorkflowContext context,
        JsonNode? payloadRoot)
    {
        if (filterTemplates is not { Count: > 0 })
        {
            return null;
        }

        var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (column, rawExpr) in filterTemplates)
        {
            if (string.IsNullOrWhiteSpace(column))
            {
                continue;
            }

            resolved[column.Trim()] = ResolveFilterExpression(rawExpr, context, payloadRoot);
        }

        return resolved;
    }

    private static string ResolveFilterExpression(string rawExpr, WorkflowContext context, JsonNode? payloadRoot)
    {
        if (string.IsNullOrWhiteSpace(rawExpr))
        {
            return string.Empty;
        }

        var trimmed = rawExpr.Trim();
        if (string.Equals(trimmed, "$identifier.value", StringComparison.OrdinalIgnoreCase))
        {
            return context.ExtractedIdentifier?.Value ?? string.Empty;
        }

        if (string.Equals(trimmed, "$identifier.type", StringComparison.OrdinalIgnoreCase))
        {
            return context.ExtractedIdentifier?.Type ?? string.Empty;
        }

        if (trimmed.StartsWith("$.", StringComparison.Ordinal))
        {
            return ResolvePayloadDotPath(payloadRoot, trimmed[2..]) ?? string.Empty;
        }

        if (trimmed.StartsWith('/'))
        {
            var segments = trimmed.TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            return ResolvePayloadSegments(payloadRoot, segments) ?? string.Empty;
        }

        return trimmed;
    }

    private static string? ResolvePayloadDotPath(JsonNode? root, string dotPath)
    {
        if (root is null || string.IsNullOrWhiteSpace(dotPath))
        {
            return null;
        }

        var segments = dotPath.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return ResolvePayloadSegments(root, segments);
    }

    private static string? ResolvePayloadSegments(JsonNode? current, string[] segments)
    {
        foreach (var segment in segments)
        {
            if (current is JsonObject obj && TryGetPropertyIgnoreCase(obj, segment, out var next))
            {
                current = next;
            }
            else
            {
                return null;
            }
        }

        if (current is not JsonValue val)
        {
            return null;
        }

        if (val.TryGetValue<string>(out var str))
        {
            return str;
        }

        if (val.TryGetValue<long>(out var lng))
        {
            return lng.ToString(CultureInfo.InvariantCulture);
        }

        if (val.TryGetValue<decimal>(out var dec))
        {
            return dec.ToString(CultureInfo.InvariantCulture);
        }

        if (val.TryGetValue<bool>(out var b))
        {
            return b ? "true" : "false";
        }

        return val.ToJsonString();
    }

    private static JsonNode? ResolvePayloadRoot(WorkflowContext context)
    {
        var rawJson = context.TryGetItem<PayloadContextItem>(out var payloadItem)
            ? payloadItem.RawPayloadJson
            : context.RawPayloadJson;

        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(rawJson);
        }
        catch
        {
            return null;
        }
    }

    private static JsonObject RowToJsonObject(IReadOnlyDictionary<string, object?> row)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in row)
        {
            obj[key] = value switch
            {
                null => null,
                JsonNode node => node.DeepClone(),
                string s => JsonValue.Create(s),
                bool b => JsonValue.Create(b),
                int i => JsonValue.Create(i),
                long l => JsonValue.Create(l),
                decimal dec => JsonValue.Create(dec),
                double d => JsonValue.Create(d),
                float f => JsonValue.Create(f),
                DateTimeOffset dto => JsonValue.Create(dto.ToString("O", CultureInfo.InvariantCulture)),
                DateTime dt => JsonValue.Create(dt.ToString("O", CultureInfo.InvariantCulture)),
                _ => JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture))
            };
        }

        return obj;
    }

    private static void SetAmbientAlias(JsonObject ambientCde, string alias, JsonNode? value)
    {
        ambientCde[alias] = value;
        var underscoreKey = alias.Replace('-', '_');
        if (!string.Equals(underscoreKey, alias, StringComparison.OrdinalIgnoreCase))
        {
            ambientCde[underscoreKey] = value?.DeepClone();
        }
    }

    private static void InjectCdeAmbient(WorkflowContext context, JsonObject cdeObj)
    {
        context.AmbientContext["cde"] = cdeObj.DeepClone();

        var ambientRoot = context.AmbientContext.TryGetValue("ambient", out var existingAmbient) &&
                          existingAmbient is JsonObject existingObj
            ? existingObj
            : new JsonObject();
        ambientRoot["cde"] = cdeObj;
        context.AmbientContext["ambient"] = ambientRoot;
    }

    private static bool TryExtractFixtureCdeData(
        IReadOnlyDictionary<string, JsonNode?>? fixtures,
        out JsonObject? cdeObj)
    {
        cdeObj = null;
        if (fixtures is null)
        {
            return false;
        }

        if (fixtures.TryGetValue("cde", out var direct) && direct is JsonObject directObj)
        {
            cdeObj = directObj.DeepClone().AsObject();
            return true;
        }

        if (fixtures.TryGetValue("ambient", out var ambientNode) &&
            ambientNode is JsonObject ambientObj &&
            ambientObj.TryGetPropertyValue("cde", out var nested) &&
            nested is JsonObject nestedObj)
        {
            cdeObj = nestedObj.DeepClone().AsObject();
            return true;
        }

        return false;
    }

    private static string? ReadStringProperty(JsonObject obj, string propertyName)
    {
        return TryGetPropertyIgnoreCase(obj, propertyName, out var node) &&
               node is JsonValue val &&
               val.TryGetValue<string>(out var str)
            ? str
            : null;
    }

    private static IReadOnlyDictionary<string, string>? ReadStringDictionary(JsonObject obj, string propertyName)
    {
        if (!TryGetPropertyIgnoreCase(obj, propertyName, out var node) || node is not JsonObject mapObj)
        {
            return null;
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in mapObj)
        {
            if (string.IsNullOrWhiteSpace(key) || value is null)
            {
                continue;
            }

            if (value is JsonValue val && val.TryGetValue<string>(out var str))
            {
                map[key.Trim()] = str;
            }
            else
            {
                map[key.Trim()] = value.ToJsonString();
            }
        }

        return map.Count > 0 ? map : null;
    }

    private static bool TryGetPropertyIgnoreCase(JsonObject obj, string name, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(name, out value))
        {
            return true;
        }

        foreach (var (key, node) in obj)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = node;
                return true;
            }
        }

        value = null;
        return false;
    }

    private void RecordFailureTrace(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        long swStart,
        string summary)
    {
        var elapsedMs = (long)Stopwatch.GetElapsedTime(swStart).TotalMilliseconds;
        context.EngineTraces.Add(new ValidationEngineTrace(
            Descriptor: EngineDescriptor,
            Outcome: SubmissionProcessOutcome.Failed,
            ItemsEvaluated: 0,
            ViolationCount: 1,
            DurationMs: elapsedMs,
            Summary: summary,
            RuntimeAddress: stepContext.RuntimeAddress));
    }

    private sealed record CdeEnrichmentSummary(int ViewCount, int TotalRows, int SkippedCount, int IssueCount);
}
