using System.Globalization;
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
using EstateDataCollection.Domain.Workflow;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Workflow.Steps;

/// <summary>
/// Opt-in, <see cref="WorkflowStepGovernanceTier.PlatformGoverned"/> workflow step executing immediately
/// after <c>identifier-extraction</c> to verify that the authenticated organisation is authorised to
/// submit data for the extracted establishment/submission identifier (e.g. URN).
/// Queries a configured CDE view via <see cref="ICdeViewProvider"/> (backed by a hosted CSV in Blob Storage
/// via <c>BlobStaticCdeViewProvider</c> today, or a future live CDE connector via <c>CompositeCdeViewProvider</c>),
/// and also honours <c>ActorEnvelope.AllowedEstablishmentIdentifiers</c> and offline <c>ambientFixtures</c>.
/// </summary>
public sealed class IdentifierAccessCheckWorkflowStep(
    ICdeViewProvider cdeViewProvider,
    IOptions<CdeViewOptions> cdeViewOptions
) : WorkflowStepBase
{
    public const string Address = "identifier-access-check";

    private readonly ICdeViewProvider _cdeViewProvider =
        cdeViewProvider ?? throw new ArgumentNullException(nameof(cdeViewProvider));
    private readonly CdeViewOptions _cdeOptions =
        (cdeViewOptions ?? throw new ArgumentNullException(nameof(cdeViewOptions))).Value;

    public static WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Address,
        DisplayName: "Identifier Access Check",
        Kind: ValidationEngineKinds.SecurityGuard,
        Description: "Verifies the authenticated organisation is allocated the extracted submission identifier via a configured CDE view (hosted CSV or live connector) or organisation allowlist.");

    public override string StepName => Address;

    public override bool DefaultEnabled => false;

    public override WorkflowStepGovernanceTier GovernanceTier => WorkflowStepGovernanceTier.PlatformGoverned;

    public override SubmissionProcessDescriptor ProcessDescriptor => SubmissionProcessCatalog.IdentifierAccessCheck;

    public override WorkflowEngineDescriptor EngineDescriptor => Descriptor;

    public override StepRunDecision CanRun(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext)
    {
        var baseDecision = base.CanRun(context, stepContext);
        if (!baseDecision.Allowed)
        {
            return baseDecision;
        }

        if (context.ExtractedIdentifier is not { } extracted || string.IsNullOrWhiteSpace(extracted.Value))
        {
            return StepRunDecision.Skip(
                "No extracted submission identifier present; skipping identifier access check.",
                recordTrace: true,
                countsAsFailure: false);
        }

        if (!context.TryGetItem<ActorContextItem>(out var actorItem) || !actorItem.Actor.IsAuthenticated)
        {
            return StepRunDecision.Skip(
                "No authenticated actor context present; skipping identifier access check.",
                recordTrace: true,
                countsAsFailure: false);
        }

        var config = ResolveEffectiveConfig(stepContext.SchemaStepPolicy?.Settings, _cdeOptions.IdentifierAccessCheck);
        var hasEnvelopeAllowlist = actorItem.Actor.ActorEnvelope?.AllowedEstablishmentIdentifiers is { Count: > 0 };
        var hasView = !string.IsNullOrWhiteSpace(config.ViewAddress);

        if (!hasView && !hasEnvelopeAllowlist)
        {
            return StepRunDecision.Skip(
                "No identifier access CDE view or organisation establishment allowlist configured.",
                recordTrace: true,
                countsAsFailure: false);
        }

        return StepRunDecision.Allow();
    }

    public override async Task<Result<WorkflowStepOutcome>> ExecuteAsync(
        WorkflowContext context,
        WorkflowStepExecutionContext stepContext,
        CancellationToken cancellationToken = default)
    {
        var identifier = context.ExtractedIdentifier!.Value;
        var actor = context.GetRequiredItem<ActorContextItem>().Actor;
        var orgKey = actor.GetOwnerOrganisationKey();
        var config = ResolveEffectiveConfig(stepContext.SchemaStepPolicy?.Settings, _cdeOptions.IdentifierAccessCheck);

        // 1. Check OrganisationEnvelope.AllowedEstablishmentIdentifiers when configured
        if (actor.ActorEnvelope is { AllowedEstablishmentIdentifiers.Count: > 0 } envelope &&
            !envelope.IsEstablishmentAllowed(identifier.Value))
        {
            return RejectUnauthorisedIdentifier(identifier.Type, identifier.Value, orgKey, source: "OrganisationEnvelope");
        }

        // 2. If no CDE view is configured, envelope allowlist already authorised this identifier
        if (string.IsNullOrWhiteSpace(config.ViewAddress))
        {
            var envSummary = $"Authorised '{orgKey}' for {identifier.Type}={identifier.Value} via OrganisationEnvelope allowlist.";
            return new WorkflowStepOutcome(
                Succeeded: true,
                Summary: envSummary,
                ItemsEvaluated: 1);
        }

        var filters = BuildResolvedFilters(config, identifier, actor, orgKey);

        // 3. Offline fixture evaluation (for SchemaVerify / unit tests)
        if (TryFindFixtureRows(context.AmbientFixtures, config.ViewAddress, out var fixtureRows))
        {
            var matchedFixture = fixtureRows.Any(row => MatchesFixtureRow(row, filters));
            if (!matchedFixture)
            {
                return RejectUnauthorisedIdentifier(identifier.Type, identifier.Value, orgKey, source: $"fixture:{config.ViewAddress}");
            }

            return new WorkflowStepOutcome(
                Succeeded: true,
                Summary: $"Authorised '{orgKey}' for {identifier.Type}={identifier.Value} via offline fixture '{config.ViewAddress}'.",
                ItemsEvaluated: 1);
        }

        // 4. Query configured CDE view via ICdeViewProvider (streaming short-circuit on first matching row)
        var queryRequest = new CdeViewQueryRequest(
            ViewAddress: config.ViewAddress,
            ResolvedFilters: filters,
            CacheSeconds: config.CacheSeconds ?? _cdeOptions.DefaultCacheSeconds,
            Connector: config.Connector);

        var checkResult = await ExecutionScope.StepAsync(
            ProcessDescriptor,
            async () =>
            {
                var queryResult = await _cdeViewProvider.QueryViewAsync(queryRequest, cancellationToken);
                if (queryResult.IsFailure)
                {
                    return Result<AccessCheckEvaluation>.Success(
                        new AccessCheckEvaluation(
                            Status: AccessCheckStatus.Unavailable,
                            Detail: queryResult.Error.Description ?? queryResult.Error.Code));
                }

                await using var response = queryResult.Value;
                if (response.Status is CdeViewResponseStatus.Unconfigured or CdeViewResponseStatus.Unavailable)
                {
                    return Result<AccessCheckEvaluation>.Success(
                        new AccessCheckEvaluation(
                            Status: AccessCheckStatus.Unavailable,
                            Detail: response.Message ?? WorkflowMessages.CdeViewProviderUnconfigured));
                }

                var matched = false;
                if (response.Dataset is not null)
                {
                    await foreach (var _ in response.Dataset.ReadRowsAsync(cancellationToken))
                    {
                        matched = true;
                        break;
                    }
                }

                return Result<AccessCheckEvaluation>.Success(
                    new AccessCheckEvaluation(
                        Status: matched ? AccessCheckStatus.Authorised : AccessCheckStatus.Denied,
                        Detail: matched
                            ? $"Authorised '{orgKey}' for {identifier.Type}={identifier.Value} via CDE view '{config.ViewAddress}'."
                            : $"No allocation row matched '{orgKey}' for {identifier.Type}={identifier.Value} in CDE view '{config.ViewAddress}'."));
            },
            eval => new ProcessStepDetails(
                Outcome: eval.Status switch
                {
                    AccessCheckStatus.Authorised => SubmissionProcessOutcome.Succeeded,
                    AccessCheckStatus.Denied => SubmissionProcessOutcome.Failed,
                    _ => config.OnUnavailable == CdeViewUnavailablePolicy.Skip
                        ? SubmissionProcessOutcome.Skipped
                        : SubmissionProcessOutcome.Failed
                },
                ItemCount: 1,
                Summary: eval.Detail,
                ErrorCode: eval.Status == AccessCheckStatus.Denied
                    ? ErrorCodes.OrganisationEstablishmentNotAllowed.GetName()
                    : null),
            runtimeAddress: stepContext.RuntimeAddress);

        if (checkResult.IsFailure)
        {
            return checkResult.Error;
        }

        var evaluation = checkResult.Value;
        switch (evaluation.Status)
        {
            case AccessCheckStatus.Authorised:
                return new WorkflowStepOutcome(
                    Succeeded: true,
                    Summary: evaluation.Detail,
                    ItemsEvaluated: 1);

            case AccessCheckStatus.Denied:
                return RejectUnauthorisedIdentifier(identifier.Type, identifier.Value, orgKey, source: config.ViewAddress);

            case AccessCheckStatus.Unavailable:
            default:
                return HandleUnavailableView(context, config, evaluation.Detail);
        }
    }

    private Result<WorkflowStepOutcome> HandleUnavailableView(
        WorkflowContext context,
        EffectiveAccessCheckConfig config,
        string reason)
    {
        switch (config.OnUnavailable)
        {
            case CdeViewUnavailablePolicy.Skip:
                return new WorkflowStepOutcome(
                    Succeeded: true,
                    WasSkipped: true,
                    TraceOutcome: SubmissionProcessOutcome.Skipped,
                    Summary: $"Identifier access view '{config.ViewAddress}' unavailable ({reason}); skipped by policy.");

            case CdeViewUnavailablePolicy.Warn:
                context.AllIssues.Add(new ValidationError(
                    PropertyPath: "$",
                    Message: WorkflowMessages.CdeViewUnavailableMessage(Address, config.ViewAddress!, reason),
                    RuleId: "IdentifierAccessCheck.ViewUnavailable",
                    Severity: RuleSeverity.Warning,
                    Action: "highlight_issue",
                    EngineId: StepId));
                return new WorkflowStepOutcome(
                    Succeeded: true,
                    Summary: $"Identifier access view '{config.ViewAddress}' unavailable ({reason}); recorded warning.",
                    ItemsEvaluated: 1,
                    ViolationCount: 1);

            case CdeViewUnavailablePolicy.Fail:
            default:
                return Error.ServiceUnavailable(
                    "CdeView.IdentifierAccessUnavailable",
                    $"Unable to verify identifier access against view '{config.ViewAddress}': {reason}");
        }
    }

    private static Result<WorkflowStepOutcome> RejectUnauthorisedIdentifier(
        string identifierType,
        string identifierValue,
        string orgKey,
        string source)
    {
        var message = ErrorMessages.OrganisationEstablishmentNotAllowed.FormatWith(new { Identifier = identifierValue });
        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.Rejected,
            httpStatus: 403,
            message: message,
            details: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["identifierType"] = identifierType,
                ["identifierValue"] = identifierValue,
                ["organisationKey"] = orgKey,
                ["accessSource"] = source
            });

        return Error.Forbidden(
            ErrorCodes.OrganisationEstablishmentNotAllowed,
            new { Identifier = identifierValue });
    }

    private static Dictionary<string, string> BuildResolvedFilters(
        EffectiveAccessCheckConfig config,
        SubmissionIdentifier identifier,
        Abstraction.IActorContext actor,
        string orgKey)
    {
        var filters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(config.IdentifierColumn))
        {
            filters[config.IdentifierColumn.Trim()] = identifier.Value;
        }

        if (!string.IsNullOrWhiteSpace(config.ActorOrgColumn))
        {
            filters[config.ActorOrgColumn.Trim()] = orgKey;
        }

        if (!string.IsNullOrWhiteSpace(config.IdentifierTypeColumn))
        {
            filters[config.IdentifierTypeColumn.Trim()] = identifier.Type;
        }

        if (config.Filters is { Count: > 0 })
        {
            foreach (var (column, rawExpr) in config.Filters)
            {
                if (string.IsNullOrWhiteSpace(column) || string.IsNullOrWhiteSpace(rawExpr))
                {
                    continue;
                }

                var resolved = ResolveTemplateToken(rawExpr, identifier, actor, orgKey);
                if (resolved is not null)
                {
                    filters[column.Trim()] = resolved;
                }
            }
        }

        return filters;
    }

    private static string? ResolveTemplateToken(
        string rawExpr,
        SubmissionIdentifier identifier,
        Abstraction.IActorContext actor,
        string orgKey)
    {
        var trimmed = rawExpr.Trim();
        if (string.Equals(trimmed, "$identifier.value", StringComparison.OrdinalIgnoreCase))
        {
            return identifier.Value;
        }

        if (string.Equals(trimmed, "$identifier.type", StringComparison.OrdinalIgnoreCase))
        {
            return identifier.Type;
        }

        if (string.Equals(trimmed, "$actor.orgKey", StringComparison.OrdinalIgnoreCase))
        {
            return orgKey;
        }

        if (string.Equals(trimmed, "$actor.actorId", StringComparison.OrdinalIgnoreCase))
        {
            return actor.ActorId;
        }

        if (string.Equals(trimmed, "$actor.type", StringComparison.OrdinalIgnoreCase))
        {
            return actor.ActorType.ToString();
        }

        return trimmed;
    }

    private static EffectiveAccessCheckConfig ResolveEffectiveConfig(
        IReadOnlyDictionary<string, JsonNode?>? stepSettings,
        IdentifierAccessCheckOptions? platformDefault)
    {
        // Security (ADR 0032 PlatformGoverned): platform-level IdentifierAccessCheck configuration ALWAYS
        // takes precedence over contract-level stepSettings so a contract cannot redirect viewAddress,
        // swap connectors/columns, override filters, or downgrade onUnavailable to weaken access controls.
        var hasPlatformView = !string.IsNullOrWhiteSpace(platformDefault?.ViewAddress);
        var viewAddress = hasPlatformView
            ? platformDefault!.ViewAddress
            : ReadStringSetting(stepSettings, "viewAddress");
        var connector = !string.IsNullOrWhiteSpace(platformDefault?.Connector)
            ? platformDefault!.Connector
            : ReadStringSetting(stepSettings, "connector");
        var identifierColumn = !string.IsNullOrWhiteSpace(platformDefault?.IdentifierColumn)
            ? platformDefault!.IdentifierColumn
            : ReadStringSetting(stepSettings, "identifierColumn") ?? "urn";
        var actorOrgColumn = !string.IsNullOrWhiteSpace(platformDefault?.ActorOrgColumn)
            ? platformDefault!.ActorOrgColumn
            : ReadStringSetting(stepSettings, "actorOrgColumn") ?? "org_key";
        var identifierTypeColumn = !string.IsNullOrWhiteSpace(platformDefault?.IdentifierTypeColumn)
            ? platformDefault!.IdentifierTypeColumn
            : ReadStringSetting(stepSettings, "identifierTypeColumn");

        var cacheSeconds = platformDefault?.CacheSeconds ?? ReadIntSetting(stepSettings, "cacheSeconds");

        var platformOnUnavailable = platformDefault?.OnUnavailable ?? CdeViewUnavailablePolicy.Fail;
        var onUnavailable = platformOnUnavailable;
        var rawOnUnavailable = ReadStringSetting(stepSettings, "onUnavailable");
        if (!string.IsNullOrWhiteSpace(rawOnUnavailable) &&
            Enum.TryParse<CdeViewUnavailablePolicy>(rawOnUnavailable, ignoreCase: true, out var parsedPolicy))
        {
            // Monotonic security ceiling: contract settings may only escalate strictness (Fail > Warn > Skip),
            // never weaken a platform-configured OnUnavailable posture.
            if (GetStrictnessRank(parsedPolicy) >= GetStrictnessRank(platformOnUnavailable))
            {
                onUnavailable = parsedPolicy;
            }
        }

        Dictionary<string, string>? mergedFilters = null;
        var stepFilters = ReadDictionarySetting(stepSettings, "filters");
        if (stepFilters is { Count: > 0 })
        {
            mergedFilters = new Dictionary<string, string>(stepFilters, StringComparer.OrdinalIgnoreCase);
        }

        if (platformDefault?.Filters is { Count: > 0 })
        {
            mergedFilters ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in platformDefault.Filters)
            {
                // Platform filters always overwrite contract filters on key collision.
                mergedFilters[k] = v;
            }
        }

        return new EffectiveAccessCheckConfig(
            ViewAddress: string.IsNullOrWhiteSpace(viewAddress) ? null : viewAddress.Trim(),
            Connector: string.IsNullOrWhiteSpace(connector) ? null : connector.Trim(),
            IdentifierColumn: identifierColumn.Trim(),
            ActorOrgColumn: actorOrgColumn.Trim(),
            IdentifierTypeColumn: string.IsNullOrWhiteSpace(identifierTypeColumn) ? null : identifierTypeColumn.Trim(),
            Filters: mergedFilters,
            CacheSeconds: cacheSeconds,
            OnUnavailable: onUnavailable);
    }

    private static int GetStrictnessRank(CdeViewUnavailablePolicy policy) => policy switch
    {
        CdeViewUnavailablePolicy.Fail => 3,
        CdeViewUnavailablePolicy.Warn => 2,
        CdeViewUnavailablePolicy.Skip => 1,
        _ => 3
    };

    private static bool TryFindFixtureRows(
        IReadOnlyDictionary<string, JsonNode?>? fixtures,
        string viewAddress,
        out IReadOnlyList<JsonObject> rows)
    {
        rows = [];
        if (fixtures is null)
        {
            return false;
        }

        JsonNode? target = null;
        if (TryGetFixtureNode(fixtures, "cde", out var cdeNode) && cdeNode is JsonObject cdeObj)
        {
            TryGetPropertyIgnoreCase(cdeObj, viewAddress, out target);
            if (target is null)
            {
                var normalised = viewAddress.Replace('-', '_');
                TryGetPropertyIgnoreCase(cdeObj, normalised, out target);
            }
        }

        if (target is null && TryGetFixtureNode(fixtures, "identifierAccess", out var directNode))
        {
            target = directNode;
        }

        if (target is JsonArray arr)
        {
            rows = arr.OfType<JsonObject>().ToArray();
            return true;
        }

        if (target is JsonObject singleObj)
        {
            rows = [singleObj];
            return true;
        }

        return false;
    }

    private static bool MatchesFixtureRow(JsonObject row, IReadOnlyDictionary<string, string> filters)
    {
        foreach (var (col, expected) in filters)
        {
            if (!TryGetPropertyIgnoreCase(row, col, out var actualNode) || actualNode is not JsonValue val)
            {
                return false;
            }

            var actual = FormatJsonValue(val);
            if (!string.Equals(actual, expected.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static string FormatJsonValue(JsonValue val)
    {
        if (val.TryGetValue<string>(out var s))
        {
            return s.Trim();
        }

        if (val.TryGetValue<bool>(out var b))
        {
            return b ? "true" : "false";
        }

        if (val.TryGetValue<long>(out var l))
        {
            return l.ToString(CultureInfo.InvariantCulture);
        }

        if (val.TryGetValue<decimal>(out var d))
        {
            return d.ToString(CultureInfo.InvariantCulture);
        }

        return val.ToJsonString().Trim('"').Trim();
    }

    private static bool TryGetFixtureNode(
        IReadOnlyDictionary<string, JsonNode?> fixtures,
        string key,
        out JsonNode? node)
    {
        node = null;
        if (TryGetDictionaryValueIgnoreCase(fixtures, key, out node))
        {
            return true;
        }

        if (TryGetDictionaryValueIgnoreCase(fixtures, "ambient", out var ambient) &&
            ambient is JsonObject ambientObj &&
            TryGetPropertyIgnoreCase(ambientObj, key, out node))
        {
            return true;
        }

        return false;
    }

    private static string? ReadStringSetting(IReadOnlyDictionary<string, JsonNode?>? settings, string key)
    {
        return TryGetDictionaryValueIgnoreCase(settings, key, out var node) &&
               node is JsonValue val &&
               val.TryGetValue<string>(out var str) &&
               !string.IsNullOrWhiteSpace(str)
            ? str.Trim()
            : null;
    }

    private static int? ReadIntSetting(IReadOnlyDictionary<string, JsonNode?>? settings, string key)
    {
        return TryGetDictionaryValueIgnoreCase(settings, key, out var node) &&
               node is JsonValue val &&
               val.TryGetValue<int>(out var i)
            ? i
            : null;
    }

    private static Dictionary<string, string>? ReadDictionarySetting(
        IReadOnlyDictionary<string, JsonNode?>? settings,
        string key)
    {
        if (!TryGetDictionaryValueIgnoreCase(settings, key, out var node) || node is not JsonObject obj)
        {
            return null;
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in obj)
        {
            if (string.IsNullOrWhiteSpace(k) || v is null)
            {
                continue;
            }

            if (v is JsonValue val)
            {
                map[k.Trim()] = FormatJsonValue(val);
            }
        }

        return map.Count > 0 ? map : null;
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

        foreach (var (k, v) in dict)
        {
            if (string.Equals(k, targetKey, StringComparison.OrdinalIgnoreCase))
            {
                value = v;
                return true;
            }
        }

        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonObject obj, string name, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(name, out value))
        {
            return true;
        }

        foreach (var (k, v) in obj)
        {
            if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase))
            {
                value = v;
                return true;
            }
        }

        value = null;
        return false;
    }

    private enum AccessCheckStatus
    {
        Authorised,
        Denied,
        Unavailable
    }

    private sealed record AccessCheckEvaluation(AccessCheckStatus Status, string Detail);

    private sealed record EffectiveAccessCheckConfig(
        string? ViewAddress,
        string? Connector,
        string IdentifierColumn,
        string ActorOrgColumn,
        string? IdentifierTypeColumn,
        IReadOnlyDictionary<string, string>? Filters,
        int? CacheSeconds,
        CdeViewUnavailablePolicy OnUnavailable);
}
