using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Cde;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Application.Models.Cde;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Contexts;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Cde;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Workflow.Steps;

/// <summary>
/// Opt-in workflow step that queries configured Common Data Environment (CDE) tabular views
/// via <see cref="ICdeViewProvider"/> (or offline <c>ambientFixtures.cde</c>), stores typed metadata in
/// <see cref="CdeViewResultsContextItem"/>, and projects filtered rows into <c>ambient.cde.&lt;alias&gt;</c>
/// for quality rule evaluation (ADR 0028, ADR 0030).
/// </summary>
public sealed class CdeViewEnrichmentWorkflowStep(
    ICdeViewProvider cdeViewProvider,
    IOptions<CdeViewOptions> cdeViewOptions,
    CdeViewEnrichmentInstrumentation instrumentation
) : WorkflowStepBase
{
    public const string Address = "cde-view-enrichment";
    public const string ViewsSettingKey = "views";

    private readonly ICdeViewProvider _cdeViewProvider =
        cdeViewProvider ?? throw new ArgumentNullException(nameof(cdeViewProvider));
    private readonly CdeViewOptions _options =
        (cdeViewOptions ?? throw new ArgumentNullException(nameof(cdeViewOptions))).Value;
    private readonly CdeViewEnrichmentInstrumentation _instrumentation =
        instrumentation ?? throw new ArgumentNullException(nameof(instrumentation));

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

        var hasViewSettings = TryGetDictionaryValueIgnoreCase(stepContext.SchemaStepPolicy?.Settings, ViewsSettingKey, out var rawViews) &&
                              rawViews is not null &&
                              rawViews is not JsonArray { Count: 0 };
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
        var parsedSpecsResult = ParseQuerySpecs(stepContext.SchemaStepPolicy?.Settings);
        if (parsedSpecsResult.IsFailure)
        {
            return parsedSpecsResult.Error;
        }

        var specs = parsedSpecsResult.Value;
        TryExtractFixtureCdeData(context.AmbientFixtures, out var fixtureCdeObj);

        var stepResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            async () =>
            {
                var ambientCde = new JsonObject();
                var loadedByAlias = new Dictionary<string, CdeViewLoadedDataset>(StringComparer.OrdinalIgnoreCase);
                var fixtureAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var fixtureNodesByNormalisedAlias = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
                var totalRows = 0;
                var skippedCount = 0;
                var issueCount = 0;
                var truncatedCount = 0;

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
                        var normalisedAlias = NormaliseAlias(trimmedAlias);
                        fixtureAliases.Add(normalisedAlias);
                        fixtureNodesByNormalisedAlias[normalisedAlias] = node;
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

                // 2. Execute each configured CDE view query spec (skipping aliases already supplied via ambientFixtures.cde)
                var payloadRoot = ResolvePayloadRoot(context);
                var maxRows = Math.Max(1, _options.MaxMaterializedRows);

                foreach (var spec in specs)
                {
                    var normalisedSpecAlias = NormaliseAlias(spec.Alias);
                    if (fixtureAliases.Contains(normalisedSpecAlias))
                    {
                        if (!ambientCde.ContainsKey(spec.Alias) &&
                            fixtureNodesByNormalisedAlias.TryGetValue(normalisedSpecAlias, out var fixtureNode))
                        {
                            SetAmbientAlias(ambientCde, spec.Alias, fixtureNode?.DeepClone());
                        }

                        continue;
                    }

                    var resolvedFilters = ResolveFilters(spec.Filters, context, payloadRoot);
                    var request = new CdeViewQueryRequest(
                        ViewAddress: spec.ViewAddress,
                        ResolvedFilters: resolvedFilters,
                        ColumnMapping: spec.Mapping,
                        CacheSeconds: spec.CacheSeconds ?? _options.DefaultCacheSeconds,
                        Connector: spec.Connector);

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
                            ref skippedCount,
                            ref issueCount);
                        continue;
                    }

                    var rows = new List<IReadOnlyDictionary<string, object?>>();
                    var jsonRows = new JsonArray();
                    var wasTruncated = false;

                    if (response.Dataset is not null)
                    {
                        try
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
                        catch (Exception ex) when (ex is JsonException or IOException)
                        {
                            HandleUnavailable(
                                context,
                                stepContext,
                                spec,
                                CdeViewResponseStatus.Unavailable,
                                ex.Message,
                                ref skippedCount,
                                ref issueCount);
                            continue;
                        }
                    }

                    if (wasTruncated)
                    {
                        truncatedCount++;
                    }

                    var columns = response.Dataset?.Columns ?? [];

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

                var hasBlocking = context.AllIssues.Any(i =>
                    string.Equals(i.EngineId, StepId, StringComparison.OrdinalIgnoreCase) &&
                    i.Severity.IsAtOrAbove(context.Policy.FailOnMinimumSeverity));

                return Result<CdeEnrichmentSummary>.Success(
                    new CdeEnrichmentSummary(loadedByAlias.Count, totalRows, skippedCount, issueCount, hasBlocking, truncatedCount, maxRows));
            },
            eval => new ProcessStepDetails(
                Outcome: eval.HasBlockingIssues
                    ? SubmissionProcessOutcome.ValidationErrorsFound
                    : SubmissionProcessOutcome.Succeeded,
                ItemCount: eval.ViewCount,
                Summary: FormatEnrichmentSummary(eval)),
            err => new ProcessStepDetails(
                Outcome: SubmissionProcessOutcome.Failed,
                Summary: err.Description ?? err.Code,
                ErrorCode: err.Code),
            runtimeAddress: stepContext.RuntimeAddress);

        if (stepResult.IsFailure)
        {
            return stepResult.Error;
        }

        var summary = stepResult.Value;
        var summaryText = FormatEnrichmentSummary(summary);

        return new WorkflowStepOutcome(
            Succeeded: !summary.HasBlockingIssues,
            Summary: summaryText,
            TraceOutcome: summary.HasBlockingIssues
                ? SubmissionProcessOutcome.ValidationErrorsFound
                : SubmissionProcessOutcome.Succeeded,
            ItemsEvaluated: summary.ViewCount,
            ViolationCount: summary.IssueCount);
    }

    private void HandleUnavailable(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CdeViewQuerySpec spec,
        CdeViewResponseStatus status,
        string reason,
        ref int skippedCount,
        ref int issueCount)
    {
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
        if (!TryGetDictionaryValueIgnoreCase(settings, ViewsSettingKey, out var rawViews) || rawViews is null)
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

            var connector = ReadStringProperty(obj, "connector");

            specs.Add(new CdeViewQuerySpec
            {
                Alias = alias.Trim(),
                ViewAddress = viewAddress.Trim(),
                Connector = string.IsNullOrWhiteSpace(connector) ? null : connector.Trim(),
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

            resolved[column.Trim()] = ResolveFilterExpression(rawExpr, context, payloadRoot)!;
        }

        return resolved;
    }

    private static string? ResolveFilterExpression(string rawExpr, WorkflowContext context, JsonNode? payloadRoot)
    {
        if (string.IsNullOrWhiteSpace(rawExpr))
        {
            return null;
        }

        var trimmed = rawExpr.Trim();
        if (string.Equals(trimmed, "$identifier.value", StringComparison.OrdinalIgnoreCase))
        {
            var idVal = context.ExtractedIdentifier?.Value;
            return string.IsNullOrWhiteSpace(idVal) ? null : idVal;
        }

        if (string.Equals(trimmed, "$identifier.type", StringComparison.OrdinalIgnoreCase))
        {
            var idType = context.ExtractedIdentifier?.Type;
            return string.IsNullOrWhiteSpace(idType) ? null : idType;
        }

        if (string.Equals(trimmed, "$actor.orgKey", StringComparison.OrdinalIgnoreCase))
        {
            return context.TryGetItem<ActorContextItem>(out var actorItem) && actorItem.Actor.IsAuthenticated
                ? actorItem.Actor.GetOwnerOrganisationKey()
                : null;
        }

        if (string.Equals(trimmed, "$actor.actorId", StringComparison.OrdinalIgnoreCase))
        {
            return context.TryGetItem<ActorContextItem>(out var actorItem) && actorItem.Actor.IsAuthenticated
                ? actorItem.Actor.ActorId
                : null;
        }

        if (string.Equals(trimmed, "$actor.type", StringComparison.OrdinalIgnoreCase))
        {
            return context.TryGetItem<ActorContextItem>(out var actorItem) && actorItem.Actor.IsAuthenticated
                ? actorItem.Actor.ActorType.ToString()
                : null;
        }

        if (trimmed.StartsWith("$.", StringComparison.Ordinal))
        {
            return ResolvePayloadDotPath(payloadRoot, trimmed[2..]);
        }

        if (trimmed.StartsWith('/'))
        {
            var segments = trimmed.TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            return ResolvePayloadSegments(payloadRoot, segments);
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
        if (context.TryGetItem<PayloadContextItem>(out var payloadItem))
        {
            return payloadItem.TryGetOrParseNode(out var cachedNode, out _) ? cachedNode : null;
        }

        var rawJson = context.RawPayloadJson;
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
        var ambientRoot = context.AmbientContext.TryGetValue("ambient", out var existingAmbient) &&
                          existingAmbient is JsonObject existingObj
            ? existingObj
            : new JsonObject();
        ambientRoot["cde"] = cdeObj;
        context.AmbientContext["ambient"] = ambientRoot;
        context.AmbientContext["cde"] = cdeObj;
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

        if (TryGetDictionaryValueIgnoreCase(fixtures, "cde", out var direct) && direct is JsonObject directObj)
        {
            cdeObj = directObj.DeepClone().AsObject();
            return true;
        }

        if (TryGetDictionaryValueIgnoreCase(fixtures, "ambient", out var ambientNode) &&
            ambientNode is JsonObject ambientObj &&
            TryGetPropertyIgnoreCase(ambientObj, "cde", out var nested) &&
            nested is JsonObject nestedObj)
        {
            cdeObj = nestedObj.DeepClone().AsObject();
            return true;
        }

        return false;
    }

    private static string NormaliseAlias(string alias)
    {
        return alias.Trim().Replace('-', '_');
    }

    private static string FormatEnrichmentSummary(CdeEnrichmentSummary summary)
    {
        var baseSummary = WorkflowMessages.LoadedCdeViewsSummary(summary.ViewCount, summary.TotalRows, summary.SkippedCount);
        return summary.TruncatedCount > 0
            ? $"{baseSummary}; {summary.TruncatedCount} view(s) truncated at {summary.MaxRows} row(s)"
            : baseSummary;
    }

    private static bool TryGetDictionaryValueIgnoreCase(
        IReadOnlyDictionary<string, JsonNode?>? dict,
        string targetKey,
        out JsonNode? value)
    {
        value = null;
        if (dict is not { Count: > 0 })
        {
            return false;
        }

        if (dict.TryGetValue(targetKey, out value))
        {
            return true;
        }

        foreach (var (key, node) in dict)
        {
            if (string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase))
            {
                value = node;
                return true;
            }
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

    private sealed record CdeEnrichmentSummary(
        int ViewCount,
        int TotalRows,
        int SkippedCount,
        int IssueCount,
        bool HasBlockingIssues,
        int TruncatedCount,
        int MaxRows);
}
