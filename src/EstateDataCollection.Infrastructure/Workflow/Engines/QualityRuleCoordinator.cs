using System.Collections.Frozen;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Dialects.Contexts;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Helpers;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Workflow.Engines;

public partial class QualityRuleCoordinator : IPreparsedBusinessLogicValidator
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly FrozenDictionary<string, IQualityRuleEngine> _engines;
    private readonly IReadOnlyList<WorkflowEngineDescriptor> _registeredDescriptors;
    private readonly FrozenSet<string> _enabledEngines;
    private readonly IReadOnlyList<IRuleContextEnricher> _contextEnrichers;
    private readonly IRuleFunctionRegistry _functionRegistry;
    private readonly IContractDialectRegistry _dialectRegistry;
    private readonly ValidationOptions _options;
    private readonly QualityRuleCoordinatorInstrumentation _instrumentation;

    [ActivatorUtilitiesConstructor]
    public QualityRuleCoordinator(
        IEnumerable<IQualityRuleEngine> engines,
        IEnumerable<IRuleContextEnricher> contextEnrichers,
        IOptions<ValidationOptions> options,
        QualityRuleCoordinatorInstrumentation instrumentation,
        IRuleFunctionRegistry? functionRegistry = null,
        IContractDialectRegistry? dialectRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(engines);
        ArgumentNullException.ThrowIfNull(contextEnrichers);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(instrumentation);

        _options = options.Value;
        _instrumentation = instrumentation;
        _functionRegistry = functionRegistry ?? RuleFunctionRegistry.Default;
        _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;

        var engineList = engines.ToList();

        _engines = engineList.ToFrozenDictionary(
            e => e.EngineName,
            e => e,
            StringComparer.OrdinalIgnoreCase);

        _registeredDescriptors = engineList
            .Select(e => e.Descriptor)
            .ToArray();

        _enabledEngines = (_options.EnabledEngines ?? ["jsonlogic", "cel", "unique"])
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        _contextEnrichers = contextEnrichers.ToArray();
    }

    public IReadOnlyList<WorkflowEngineDescriptor> GetRegisteredEngines()
    {
        return _registeredDescriptors;
    }

    public Result<IReadOnlyList<ValidationMessage>> ValidateRulesSyntax(
        string rawRulesJson,
        out IReadOnlyList<BusinessRule>? parsedRules)
    {
        parsedRules = null;

        if (string.IsNullOrWhiteSpace(rawRulesJson))
        {
            return Result<IReadOnlyList<ValidationMessage>>.Success([
                new ValidationMessage(typeof(QualityRuleCoordinator), null, WorkflowMessages.RulesJsonEmptyOrNull, source: ValidationSources.Rule)
            ]);
        }

        List<BusinessRule> rules;
        try
        {
            var deserialized = JsonSerializer.Deserialize<List<BusinessRule>>(rawRulesJson, JsonOptions);
            if (deserialized is null || deserialized.Count == 0)
            {
                return Result<IReadOnlyList<ValidationMessage>>.Success([
                    new ValidationMessage(typeof(QualityRuleCoordinator), null, WorkflowMessages.RulesJsonMustContainRule, source: ValidationSources.Rule)
                ]);
            }
            rules = deserialized;
        }
        catch (Exception ex)
        {
            return Result<IReadOnlyList<ValidationMessage>>.Success([
                new ValidationMessage(typeof(QualityRuleCoordinator), null, WorkflowMessages.MalformedRulesJsonSyntax(ex.Message), source: ValidationSources.Rule)
            ]);
        }

        var syntaxErrors = new List<ValidationMessage>();

        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            var ruleId = string.IsNullOrWhiteSpace(rule.Id) ? $"Rule[{i}]" : rule.Id;

            if (string.IsNullOrWhiteSpace(rule.Id))
            {
                syntaxErrors.Add(new ValidationMessage(typeof(QualityRuleCoordinator), ruleId, WorkflowMessages.RuleIdRequired, source: ValidationSources.Rule, ruleId: ruleId));
            }

            if (string.IsNullOrWhiteSpace(rule.Description))
            {
                syntaxErrors.Add(new ValidationMessage(typeof(QualityRuleCoordinator), ruleId, WorkflowMessages.RuleDescriptionRequired, source: ValidationSources.Rule, ruleId: ruleId));
            }

            if (string.IsNullOrWhiteSpace(rule.Path))
            {
                syntaxErrors.Add(new ValidationMessage(typeof(QualityRuleCoordinator), ruleId, WorkflowMessages.RulePathRequired, source: ValidationSources.Rule, ruleId: ruleId));
            }

            // ODCS rules use 'description' + 'implementation', whereas standalone rules use 'message' + 'assert'.
            // Unique rules may specify 'fields', and advisory Info rules may omit implementation/assert.
            if (string.IsNullOrWhiteSpace(rule.Message) &&
                rule.Implementation is null &&
                rule.Fields is not { Count: > 0 } &&
                rule.Severity != RuleSeverity.Info)
            {
                syntaxErrors.Add(new ValidationMessage(typeof(QualityRuleCoordinator), ruleId, WorkflowMessages.RuleMessageRequired, source: ValidationSources.Rule, ruleId: ruleId));
            }

            var engineName = rule.ResolveEngine(_options.DefaultEngine);
            if (!TryResolveEngine(engineName, out var engine, out var engineError))
            {
                if (_options.UnknownEngineBehavior == UnknownEngineBehavior.Fail)
                {
                    syntaxErrors.Add(new ValidationMessage(typeof(QualityRuleCoordinator), ruleId, $"{engineError}", source: ValidationSources.Rule, ruleId: ruleId));
                }
                else
                {
                    _instrumentation.EngineSkipped(ruleId, engineName);
                }
                continue;
            }

            var isBatchOrFieldsRule = engine is IBatchQualityRuleEngine || rule.Fields is { Count: > 0 };
            if (rule.EffectiveAssertion is null && !isBatchOrFieldsRule)
            {
                if (rule.Severity != RuleSeverity.Info)
                {
                    syntaxErrors.Add(new ValidationMessage(typeof(QualityRuleCoordinator), ruleId, WorkflowMessages.RuleAssertionRequired, source: ValidationSources.Rule, ruleId: ruleId));
                }
            }
            else
            {
                var engineSyntaxErrors = engine!.ValidateSyntax(rule, ruleId);
                if (engineSyntaxErrors.Count > 0)
                {
                    syntaxErrors.AddRange(engineSyntaxErrors);
                }
            }
        }

        if (syntaxErrors.Count > 0)
        {
            return syntaxErrors;
        }

        parsedRules = rules;
        return Result<IReadOnlyList<ValidationMessage>>.Success([]);
    }

    public Task<Result<BusinessRuleValidationResult>> ValidateAsync(
        string payloadJson,
        IReadOnlyList<BusinessRule> rules,
        CancellationToken cancellationToken = default)
    {
        return ValidateAsync(
            payloadJson,
            rules,
            additionalAmbientContext: null,
            numericToleranceOverride: null,
            cancellationToken);
    }

    public Task<Result<BusinessRuleValidationResult>> ValidateAsync(
        string payloadJson,
        IReadOnlyList<BusinessRule> rules,
        IReadOnlyDictionary<string, JsonNode?>? additionalAmbientContext,
        double? numericToleranceOverride = null,
        CancellationToken cancellationToken = default)
    {
        return ValidateAsync(
            payloadJson,
            rules,
            new BusinessRuleValidationOptions(
                AdditionalAmbientContext: additionalAmbientContext,
                NumericToleranceOverride: numericToleranceOverride),
            cancellationToken);
    }

    public async Task<Result<BusinessRuleValidationResult>> ValidateAsync(
        string payloadJson,
        IReadOnlyList<BusinessRule> rules,
        BusinessRuleValidationOptions validationOptions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(validationOptions);

        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return Error.Validation(ErrorCodes.JsonEmptyPayload);
        }

        var dialect = _dialectRegistry.ResolveValidationOptions(validationOptions);
        var dialectRuleEvaluator = dialect.AsCapability<IDialectRuleEvaluator>();
        var dialectPolicyProvider = dialect.AsCapability<IDialectPolicyProvider>();
        var hasDialectRules = dialectRuleEvaluator?.HasAdditionalRules(validationOptions) == true;
        var manifestBinding = validationOptions.FilePolicy is { Enabled: true }
            ? (validationOptions.FilePolicy.ManifestBinding ?? dialectPolicyProvider?.GetDefaultFileManifestBinding())
            : null;
        if ((rules is null || rules.Count == 0) && !hasDialectRules && manifestBinding is null)
        {
            return Result<BusinessRuleValidationResult>.Success(
                new BusinessRuleValidationResult(Errors: [], EngineTraces: [], Issues: ValidationIssuesHelper.EmptyIssues));
        }

        var effectiveEpsilon = validationOptions.NumericToleranceOverride
                               ?? NumericToleranceScope.Current
                               ?? (_options.CurrencyRoundingTolerance is { } currency
                                   ? (double)currency
                                   : _options.FloatArtifactEpsilon);
        using var toleranceScope = NumericToleranceScope.Push(effectiveEpsilon);

        try
        {
            var effectiveRules = rules ?? [];
            _instrumentation.ValidationStarted(effectiveRules.Count);

            JsonNode? rootNode = validationOptions.PreparsedRootNode;
            if (rootNode is null)
            {
                try
                {
                    rootNode = JsonNode.Parse(payloadJson);
                }
                catch (JsonException ex)
                {
                    _instrumentation.ValidationMalformedJson(ex.Message);
                    return Error.Validation(ErrorCodes.JsonMalformed, new { ex.Message });
                }
            }

            if (rootNode is null)
            {
                return Error.Validation(ErrorCodes.JsonEmptyPayload);
            }

            var ambientContext = BuildMergedAmbientContext(rootNode, validationOptions.AdditionalAmbientContext);
            var isLiveSubmission = validationOptions.OperationKind is WorkflowOperationKind.SubmissionDraft
                or WorkflowOperationKind.SubmissionFinalise
                or WorkflowOperationKind.SubmissionStatus;

            using var validationTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            validationTimeoutCts.CancelAfter(TimeSpan.FromSeconds(60));

            var fnContext = new RuleFunctionExecutionContext
            {
                RootPayload = rootNode,
                AmbientContext = ambientContext,
                DialectAttachments = validationOptions.DialectAttachments,
                ValidationPolicy = validationOptions.ValidationPolicy,
                IsLiveSubmission = isLiveSubmission,
                TargetEnrichers = _contextEnrichers,
                EvaluationCancellationToken = validationTimeoutCts.Token
            };

            foreach (var initializer in _functionRegistry.GetContextInitializers())
            {
                initializer.Initialize(fnContext);
            }

            using var functionScope = RuleFunctionScope.Push(fnContext);

            var violations = new List<ValidationError>();
            var resolvedRules = new List<ResolvedRuleEntry>(effectiveRules.Count);
            var traceAccumulators = new Dictionary<string, EngineTraceAccumulator>(StringComparer.OrdinalIgnoreCase);

            EngineTraceAccumulator GetOrCreateAccumulator(WorkflowEngineDescriptor descriptor)
            {
                if (!traceAccumulators.TryGetValue(descriptor.EngineId, out var acc))
                {
                    acc = new EngineTraceAccumulator(descriptor);
                    traceAccumulators[descriptor.EngineId] = acc;
                }

                return acc;
            }

            // Step 1: Resolve engines across ALL severities (Critical, Error, Warning, Info)
            for (var i = 0; i < effectiveRules.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var rule = effectiveRules[i];
                var engineName = rule.ResolveEngine(_options.DefaultEngine);

                if (!TryResolveEngine(engineName, out var engine, out var engineError))
                {
                    var unknownDescriptor = ResolveDescriptorOrFallback(engineName);
                    var unknownAcc = GetOrCreateAccumulator(unknownDescriptor);

                    if (_options.UnknownEngineBehavior == UnknownEngineBehavior.Fail)
                    {
                        var path = string.IsNullOrWhiteSpace(rule.Path) ? "/" : $"/{rule.Path.Replace('.', '/')}";
                        violations.Add(new ValidationError(
                            PropertyPath: path,
                            Message: WorkflowMessages.RuleErrorPrefixed(rule.Id, engineError),
                            RuleId: rule.Id,
                            Severity: rule.Severity,
                            Action: rule.EffectiveAction,
                            EngineId: engineName));
                        unknownAcc.RulesEvaluatedCount++;
                        unknownAcc.ViolationCount++;
                        unknownAcc.HasFailure = true;
                        unknownAcc.LastErrorSummary = engineError;
                    }
                    else
                    {
                        _instrumentation.EngineSkipped(rule.Id, engineName);
                        unknownAcc.SkippedUnknownCount++;
                        unknownAcc.LastErrorSummary ??= WorkflowMessages.UnknownEngineSkippedSummary(engineName);
                    }
                    continue;
                }

                if (rule.EffectiveAssertion is not null ||
                    rule.Fields is { Count: > 0 } ||
                    engine is IBatchQualityRuleEngine ||
                    rule.Severity == RuleSeverity.Info)
                {
                    resolvedRules.Add(new ResolvedRuleEntry(rule, engine!, i));
                    _ = GetOrCreateAccumulator(engine!.Descriptor);
                }
            }

            int? haltedAfterStage = null;

            if (resolvedRules.Count > 0)
            {
                // Step 2: Topological & runbook sort by (Stage, Order) honoring DependsOn
                var orderedRules = SortRulesForRunbook(resolvedRules);
                var rawTargetCache = new Dictionary<string, IReadOnlyList<RuleTargetResolver.ResolvedRuleTarget>>(StringComparer.Ordinal);
                var enrichedTargetCache = new Dictionary<string, IReadOnlyList<(RuleTargetResolver.ResolvedRuleTarget Target, JsonNode EnrichedNode)>>(StringComparer.Ordinal);
                var failedRuleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                IReadOnlyList<RuleTargetResolver.ResolvedRuleTarget> GetOrResolveRawTargets(string path)
                {
                    if (rawTargetCache.TryGetValue(path, out var cachedRaw))
                    {
                        return cachedRaw;
                    }

                    var targets = RuleTargetResolver.ResolvePathTargets(rootNode, path);
                    rawTargetCache[path] = targets;
                    return targets;
                }

                var enrichedPathRefCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var r in orderedRules)
                {
                    if (r.Engine is not IBatchQualityRuleEngine &&
                        !string.Equals(r.Engine.EngineName, "cel", StringComparison.OrdinalIgnoreCase))
                    {
                        var p = r.Rule.Path ?? string.Empty;
                        enrichedPathRefCounts[p] = enrichedPathRefCounts.TryGetValue(p, out var c) ? c + 1 : 1;
                    }
                }

                IReadOnlyList<(RuleTargetResolver.ResolvedRuleTarget Target, JsonNode EnrichedNode)> GetOrResolveEnrichedTargets(string path)
                {
                    if (enrichedTargetCache.TryGetValue(path, out var cached))
                    {
                        return cached;
                    }

                    var targets = GetOrResolveRawTargets(path);
                    var prepared = new List<(RuleTargetResolver.ResolvedRuleTarget, JsonNode)>(targets.Count);
                    foreach (var target in targets)
                    {
                        var enriched = RuleTargetResolver.CreateEnrichedContextNode(
                            target.ContextNode,
                            target.ChildFocusNode,
                            rootNode,
                            ambientContext,
                            _contextEnrichers,
                            target.Ancestors,
                            target.Index);
                        prepared.Add((target, enriched));
                    }

                    // Only cache deep-cloned enriched trees when >1 non-CEL rule shares the same path.
                    if (enrichedPathRefCounts.TryGetValue(path, out var refCount) && refCount > 1)
                    {
                        enrichedTargetCache[path] = prepared;
                    }

                    return prepared;
                }

                // Step 3: Evaluate ordered rules with dependency-skipping and critical/stop-on-failure stage halting
                foreach (var entry in orderedRules)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var rule = entry.Rule;
                    var engine = entry.Engine;
                    var acc = GetOrCreateAccumulator(engine.Descriptor);

                    if (haltedAfterStage.HasValue && rule.Stage > haltedAfterStage.Value)
                    {
                        var haltReason = WorkflowMessages.RunbookHaltedEarlierStage;
                        acc.SkippedRunbookCount++;
                        acc.LastErrorSummary ??= haltReason;
                        _instrumentation.RuleSkippedByRunbook(rule.Id, haltReason);
                        continue;
                    }

                    if (HasFailedDependency(rule, failedRuleIds, out var failedDependencyId))
                    {
                        var depReason = WorkflowMessages.RunbookUpstreamDependencyFailed(failedDependencyId);
                        acc.SkippedRunbookCount++;
                        acc.LastErrorSummary ??= depReason;
                        _instrumentation.RuleSkippedByRunbook(rule.Id, depReason);
                        continue;
                    }

                    acc.RulesEvaluatedCount++;
                    var ruleFailed = false;

                    if (engine is IBatchQualityRuleEngine batchEngine &&
                        (rule.Severity != RuleSeverity.Info || rule.EffectiveAssertion is not null || rule.Fields is { Count: > 0 }))
                    {
                        var rawTargets = GetOrResolveRawTargets(rule.Path ?? string.Empty);
                        var batchItems = new List<ResolvedTargetItem>(rawTargets.Count);
                        foreach (var target in rawTargets)
                        {
                            var targetPath = string.IsNullOrWhiteSpace(target.InstancePath) ? (rule.Path ?? "/") : target.InstancePath;
                            batchItems.Add(new ResolvedTargetItem(
                                targetPath,
                                target.ContextNode,
                                target.ChildFocusNode,
                                target.Ancestors,
                                target.Index,
                                ambientContext));
                        }

                        var batchStart = Stopwatch.GetTimestamp();
                        var batchOutcome = batchEngine.EvaluateBatch(rule, batchItems, rootNode);
                        acc.ElapsedTicks += Stopwatch.GetTimestamp() - batchStart;

                        if (batchOutcome.IsFailure)
                        {
                            var errMsg = batchOutcome.Error.Description ?? WorkflowMessages.RuleEvaluationFailedFallback(rule.Id);
                            var fallbackPath = batchItems.Count > 0 ? batchItems[0].TargetPath : (rule.Path ?? "/");
                            violations.Add(new ValidationError(
                                PropertyPath: fallbackPath,
                                Message: errMsg,
                                RuleId: rule.Id,
                                Severity: rule.Severity,
                                Action: rule.EffectiveAction,
                                EngineId: engine.EngineName));
                            acc.ViolationCount++;
                            acc.HasFailure = true;
                            acc.LastErrorSummary ??= errMsg;
                            ruleFailed = true;
                        }
                        else if (batchOutcome.Value.Count > 0)
                        {
                            foreach (var violation in batchOutcome.Value)
                            {
                                var msg = !string.IsNullOrWhiteSpace(violation.Message)
                                    ? violation.Message!
                                    : rule.EffectiveMessage;
                                _instrumentation.RuleViolation(
                                    rule.Id,
                                    engine.EngineName,
                                    rule.Severity.ToKeyString(),
                                    violation.TargetPath,
                                    msg);
                                violations.Add(new ValidationError(
                                    PropertyPath: violation.TargetPath,
                                    Message: msg,
                                    RuleId: rule.Id,
                                    Severity: rule.Severity,
                                    Action: rule.EffectiveAction,
                                    EngineId: engine.EngineName));
                                acc.ViolationCount++;
                                ruleFailed = true;
                            }
                        }
                    }
                    else
                    {
                        // All CEL rules use zero-clone shared CelValue bindings (avoiding O(N*S) deep-cloning
                        // of rootNode and ambientContext per array item).
                        var isCelEngine = string.Equals(engine.EngineName, "cel", StringComparison.OrdinalIgnoreCase);
                        var pathTargets = isCelEngine
                            ? GetOrResolveRawTargets(rule.Path ?? string.Empty)
                                .Select(t => (Target: t, EnrichedNode: t.ContextNode))
                                .ToList()
                            : GetOrResolveEnrichedTargets(rule.Path ?? string.Empty);

                        foreach (var (target, enrichedNode) in pathTargets)
                        {
                            var targetPath = string.IsNullOrWhiteSpace(target.InstancePath) ? (rule.Path ?? "/") : target.InstancePath;

                            // Advisory Info rule without assertion: emit advisory notice directly at target path
                            if (rule.EffectiveAssertion is null)
                            {
                                violations.Add(new ValidationError(
                                    PropertyPath: targetPath,
                                    Message: rule.EffectiveMessage,
                                    RuleId: rule.Id,
                                    Severity: RuleSeverity.Info,
                                    Action: rule.EffectiveAction,
                                    EngineId: engine.EngineName));
                                acc.AdvisoryInfoCount++;
                                continue;
                            }

                            fnContext.CurrentTargetNode = target.ContextNode;
                            fnContext.CurrentEnclosingParent = target.EnclosingParent;
                            fnContext.CurrentChildFocusNode = target.ChildFocusNode;
                            fnContext.CurrentAncestors = target.Ancestors;
                            fnContext.CurrentIndex = target.Index;

                            var evalStart = Stopwatch.GetTimestamp();
                            var evalOutcome = engine.Evaluate(rule, enrichedNode, rootNode);
                            acc.ElapsedTicks += Stopwatch.GetTimestamp() - evalStart;

                            if (evalOutcome.IsFailure)
                            {
                                var errMsg = evalOutcome.Error.Description ?? WorkflowMessages.RuleEvaluationFailedFallback(rule.Id);
                                violations.Add(new ValidationError(
                                    PropertyPath: targetPath,
                                    Message: errMsg,
                                    RuleId: rule.Id,
                                    Severity: rule.Severity,
                                    Action: rule.EffectiveAction,
                                    EngineId: engine.EngineName));
                                acc.ViolationCount++;
                                acc.HasFailure = true;
                                acc.LastErrorSummary ??= errMsg;
                                ruleFailed = true;
                                continue;
                            }

                            if (!evalOutcome.Value)
                            {
                                var downgradedSeverity = rule.Severity;
                                var wasDowngraded = dialectRuleEvaluator is not null &&
                                                    dialectRuleEvaluator.TryDowngradeRuleViolation(
                                                        rule,
                                                        target.ContextNode,
                                                        fnContext,
                                                        validationOptions.ValidationPolicy,
                                                        out downgradedSeverity);
                                var effectiveSeverity = wasDowngraded ? downgradedSeverity : rule.Severity;
                                var effectiveAction = effectiveSeverity == RuleSeverity.Warning
                                    ? "highlight_issue"
                                    : rule.EffectiveAction;

                                _instrumentation.RuleViolation(
                                    rule.Id,
                                    engine.EngineName,
                                    effectiveSeverity.ToKeyString(),
                                    targetPath,
                                    rule.EffectiveMessage);
                                violations.Add(new ValidationError(
                                    PropertyPath: targetPath,
                                    Message: rule.EffectiveMessage,
                                    RuleId: rule.Id,
                                    Severity: effectiveSeverity,
                                    Action: effectiveAction,
                                    EngineId: engine.EngineName));
                                acc.ViolationCount++;
                                var failMinSeverity = validationOptions.ValidationPolicy?.FailOnMinimumSeverity ?? RuleSeverity.Error;
                                if (!wasDowngraded || effectiveSeverity.IsAtOrAbove(failMinSeverity))
                                {
                                    ruleFailed = true;
                                }
                            }
                        }

                        fnContext.CurrentTargetNode = null;
                        fnContext.CurrentEnclosingParent = null;
                    }

                    if (ruleFailed)
                    {
                        if (!string.IsNullOrWhiteSpace(rule.Id))
                        {
                            failedRuleIds.Add(rule.Id);
                        }

                        if (rule.EffectiveStopOnFailure)
                        {
                            haltedAfterStage ??= rule.Stage;
                        }
                    }
                }
            }

            // Pass B: Dialect-specific additional executable rules (e.g. entity-scoped survey question rules).
            // Respect StopOnFailure stage halting from Pass A so critical structural failures short-circuit Pass B.
            if (hasDialectRules && dialectRuleEvaluator is not null && !haltedAfterStage.HasValue)
            {
                dialectRuleEvaluator.EvaluateAdditionalRules(new ContractDialectRuleEvaluationContext(
                    rootNode,
                    fnContext,
                    validationOptions,
                    violations,
                    engineName => TryResolveEngine(engineName, out var resolvedEngine, out _) ? resolvedEngine : null,
                    (descriptor, evalCount, violCount, ticks, hasFail, lastErr) =>
                    {
                        var acc = GetOrCreateAccumulator(descriptor);
                        acc.RulesEvaluatedCount += evalCount;
                        acc.ViolationCount += violCount;
                        acc.ElapsedTicks += ticks;
                        if (hasFail)
                        {
                            acc.HasFailure = true;
                            acc.LastErrorSummary ??= lastErr;
                        }
                    },
                    (ruleId, engineName, sevKey, path, msg) => _instrumentation.RuleViolation(ruleId, engineName, sevKey, path, msg),
                    cancellationToken));
            }

            // Pass C: Generic file-manifest cross-verification (works for any schema with FilePolicy.Enabled & ManifestBinding)
            if (manifestBinding is not null)
            {
                EvaluateFileManifestCrossVerification(
                    rootNode,
                    ambientContext,
                    manifestBinding,
                    validationOptions,
                    violations,
                    GetOrCreateAccumulator);
            }

            var engineTraces = traceAccumulators.Values
                .Select(acc => acc.ToTrace())
                .ToArray();
            var groupedIssues = ValidationIssuesHelper.GroupBySeverity(violations);

            if (violations.Count > 0)
            {
                _instrumentation.ValidationFailed(violations.Count);
                return new BusinessRuleValidationResult(violations, engineTraces, groupedIssues);
            }

            _instrumentation.ValidationPassed();
            return new BusinessRuleValidationResult(
                Errors: [],
                EngineTraces: engineTraces,
                Issues: groupedIssues);
        }
        catch (JsonException ex)
        {
            _instrumentation.ValidationMalformedJson(ex.Message);
            return Error.Validation(ErrorCodes.JsonMalformed, new { ex.Message });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _instrumentation.ValidationMalformedJson(ex.Message);
            return Error.Failure(
                ErrorCodes.SchemaVerificationFailed.GetName(),
                $"Unexpected error during quality rule evaluation: {ex.Message}");
        }
    }

    private IReadOnlyDictionary<string, JsonNode?> BuildMergedAmbientContext(
        JsonNode rootNode,
        IReadOnlyDictionary<string, JsonNode?>? additionalAmbientContext)
    {
        var baseAmbient = RuleTargetResolver.BuildAmbientContext(rootNode, _contextEnrichers);
        var merged = new Dictionary<string, JsonNode?>(baseAmbient, StringComparer.Ordinal);
        if (additionalAmbientContext is not null)
        {
            foreach (var (key, value) in additionalAmbientContext)
            {
                merged[key] = value;
            }
        }

        var existingAmbientObj = merged.TryGetValue("ambient", out var existingAmbient) && existingAmbient is JsonObject obj
            ? obj
            : null;

        // Avoid cloning ambient subtrees when all nested keys are already present on existingAmbientObj.
        var needsAmbientMutation =
            (merged.TryGetValue("reference", out var refNode) && refNode is not null && (existingAmbientObj is null || !existingAmbientObj.ContainsKey("reference"))) ||
            (merged.TryGetValue("cross_submission", out var crossNode) && crossNode is not null && (existingAmbientObj is null || !existingAmbientObj.ContainsKey("cross_submission"))) ||
            (merged.TryGetValue("cde", out var cdeNode) && cdeNode is not null && (existingAmbientObj is null || !existingAmbientObj.ContainsKey("cde")));

        JsonObject ambientRoot;
        if (needsAmbientMutation)
        {
            ambientRoot = existingAmbientObj is not null ? existingAmbientObj.DeepClone().AsObject() : new JsonObject();
            if (merged.TryGetValue("reference", out var r) && r is not null && !ambientRoot.ContainsKey("reference"))
            {
                ambientRoot["reference"] = r.DeepClone();
            }

            if (merged.TryGetValue("cross_submission", out var cs) && cs is not null && !ambientRoot.ContainsKey("cross_submission"))
            {
                ambientRoot["cross_submission"] = cs.DeepClone();
            }

            if (merged.TryGetValue("cde", out var c) && c is not null && !ambientRoot.ContainsKey("cde"))
            {
                ambientRoot["cde"] = c.DeepClone();
            }
        }
        else
        {
            ambientRoot = existingAmbientObj ?? new JsonObject();
        }

        if (ambientRoot.TryGetPropertyValue("reference", out var nestedRef) && nestedRef is not null && !merged.ContainsKey("reference"))
        {
            merged["reference"] = nestedRef;
        }

        if (ambientRoot.TryGetPropertyValue("cross_submission", out var nestedCross) && nestedCross is not null && !merged.ContainsKey("cross_submission"))
        {
            merged["cross_submission"] = nestedCross;
        }

        if (ambientRoot.TryGetPropertyValue("cde", out var nestedCde) && nestedCde is not null && !merged.ContainsKey("cde"))
        {
            merged["cde"] = nestedCde;
        }

        if (ambientRoot.Count > 0)
        {
            merged["ambient"] = ambientRoot;
        }

        return merged;
    }
}
