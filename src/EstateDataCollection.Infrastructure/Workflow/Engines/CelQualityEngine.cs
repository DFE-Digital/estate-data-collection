using System.Collections;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Celly;
using Celly.Common;
using Celly.Interpreter;
using Celly.Providers;
using Celly.Stdlib;
using Celly.Values;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Workflow.Engines;

public sealed class CelQualityEngine : IQualityRuleEngine
{
    private const string ParentAlias = "__edc_parent";
    private const string AncestorsAlias = "__edc_ancestors";
    private const string RootAlias = "__edc_root";
    private const string IndexAlias = "__edc_index";
    private const string CelRootCacheStateKey = "cel:rootValue";
    private const string CelRootTopLevelMapStateKey = "cel:rootTopLevelMap";
    private const string CelAmbientMapStateKey = "cel:ambientCelMap";
    private const string CelTargetCacheStateKey = "cel:targetCache";
    private const string CelParentCacheStateKey = "cel:parentCache";
    private const string CelParentChainCacheStateKey = "cel:parentChainCache";
    private const string CelEnrichedSelfCacheStateKey = "cel:enrichedSelfCache";

    private sealed record CachedTargetValue(CelValue Cel, Dictionary<string, object?>? Map);

    private static readonly ConditionalWeakTable<object, CelValue> SharedCelValueCache = new();

    private const int MaxCompiledCacheEntries = 8_192;
    private static readonly TimeSpan CompiledCacheSlidingExpiration = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan PerEvaluationTimeout = TimeSpan.FromSeconds(5);

    private readonly ValidationOptions _options;
    private readonly IRuleFunctionRegistry _functionRegistry;
    private readonly CelEnv _env;
    private readonly MemoryCache _compiledCache = new(new MemoryCacheOptions { SizeLimit = MaxCompiledCacheEntries });

    [ActivatorUtilitiesConstructor]
    public CelQualityEngine(
        IOptions<ValidationOptions> options,
        IRuleFunctionRegistry? functionRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options.Value;
        _functionRegistry = functionRegistry ?? RuleFunctionRegistry.Default;
        _env = CelEnv.Create(new CelEnvSettings
        {
            EnableOptionalSyntax = true,
            ConfigureFunctions = ConfigureFunctions
        });

        Descriptor = new WorkflowEngineDescriptor(
            EngineId: "cel",
            DisplayName: WorkflowMessages.CelDisplayName,
            Kind: ValidationEngineKinds.QualityRule,
            Description: WorkflowMessages.CelDescription(_options.CelMaxIterations > 0 ? _options.CelMaxIterations : 10_000));
    }

    public string EngineName => "cel";

    public WorkflowEngineDescriptor Descriptor { get; }

    public IReadOnlyList<ValidationMessage> ValidateSyntax(BusinessRule rule, string ruleId)
    {
        var exprText = ExtractExpressionString(rule.EffectiveAssertion);
        if (string.IsNullOrWhiteSpace(exprText))
        {
            return [new ValidationMessage(typeof(CelQualityEngine), ruleId, WorkflowMessages.CelImplementationRequired, source: ValidationSources.Rule, ruleId: ruleId)];
        }

        try
        {
            _ = GetOrCompileProgram(exprText);
            return [];
        }
        catch (Exception ex)
        {
            return [new ValidationMessage(typeof(CelQualityEngine), ruleId, WorkflowMessages.InvalidCelSyntax(ex.Message), source: ValidationSources.Rule, ruleId: ruleId)];
        }
    }

    private CelProgram GetOrCompileProgram(string rawExpr)
    {
        if (_compiledCache.TryGetValue(rawExpr, out CelProgram? cached) && cached is not null)
        {
            return cached;
        }

        var normalized = NormaliseCelExpression(rawExpr);
        var compiled = _env.Compile(normalized);
        _compiledCache.Set(
            rawExpr,
            compiled,
            new MemoryCacheEntryOptions
            {
                Size = 1,
                SlidingExpiration = CompiledCacheSlidingExpiration
            });
        return compiled;
    }

    public Result<bool> Evaluate(BusinessRule rule, JsonNode enrichedContextNode, JsonNode rootNode)
    {
        var exprText = ExtractExpressionString(rule.EffectiveAssertion);
        if (string.IsNullOrWhiteSpace(exprText))
        {
            return Error.Validation(ErrorCodes.SchemaVerificationFailed.GetName(), WorkflowMessages.CelExpressionEmpty(rule.Id));
        }

        try
        {
            var program = GetOrCompileProgram(exprText);

            var bindings = BuildBindings(enrichedContextNode, rootNode);
            var activation = new MapActivation(bindings, NativeTypeAdapter.Instance);

            var scope = RuleFunctionScope.Current;
            CancellationTokenSource? standaloneTimeoutCts = null;
            CancellationToken evalToken;
            if (scope is not null && scope.EvaluationCancellationToken.CanBeCanceled)
            {
                evalToken = scope.EvaluationCancellationToken;
            }
            else
            {
                standaloneTimeoutCts = new CancellationTokenSource(PerEvaluationTimeout);
                evalToken = standaloneTimeoutCts.Token;
            }

            try
            {
                var limits = new EvalLimits
                {
                    MaxIterations = _options.CelMaxIterations > 0 ? _options.CelMaxIterations : 10_000,
                    CancellationToken = evalToken
                };

                var effectiveEpsilon = NumericToleranceScope.Current
                                       ?? (_options.CurrencyRoundingTolerance is { } currency
                                           ? (double)currency
                                           : _options.FloatArtifactEpsilon);

                using var _ = NumericToleranceScope.Push(effectiveEpsilon);
                var result = program.Eval(activation, limits);

                if (result is ErrorValue errVal)
                {
                    return Error.Validation(ErrorCodes.SchemaVerificationFailed.GetName(), WorkflowMessages.CelEvaluationError(rule.Id, errVal));
                }

                var native = result.ToNative();
                if (native is bool boolResult)
                {
                    return boolResult;
                }

                return Error.Validation(
                    ErrorCodes.SchemaVerificationFailed.GetName(),
                    WorkflowMessages.CelMustReturnBool(rule.Id, result.Type.Name));
            }
            finally
            {
                standaloneTimeoutCts?.Dispose();
            }
        }
        catch (Exception ex)
        {
            return Error.Validation(ErrorCodes.SchemaVerificationFailed.GetName(), WorkflowMessages.CelEvaluationFailed(rule.Id, ex.Message));
        }
    }

    private void ConfigureFunctions(FunctionRegistry registry)
    {
        ConfigureToleranceAndArithmeticOperators(registry);

        // Register all engine-agnostic built-in functions targeting CEL dynamically from IRuleFunctionRegistry.
        foreach (var fn in _functionRegistry.GetFunctionsForEngine(EngineName))
        {
            var captured = fn;
            registry.Register(captured.Descriptor.Name, celArgs => InvokeRegisteredFunction(captured, celArgs));
        }
    }

    private static CelValue InvokeRegisteredFunction(IBuiltInRuleFunction fn, CelValue[] celArgs)
    {
        if (celArgs.Length < fn.Descriptor.MinArity || celArgs.Length > fn.Descriptor.MaxArity)
        {
            return new ErrorValue(
                $"Function '{fn.Descriptor.Name}' expected {fn.Descriptor.MinArity}..{fn.Descriptor.MaxArity} argument(s), got {celArgs.Length}.");
        }

        var clrArgs = new object?[celArgs.Length];
        for (var i = 0; i < celArgs.Length; i++)
        {
            clrArgs[i] = UnwrapCelValue(celArgs[i]);
        }

        var result = fn.Invoke(clrArgs, RuleFunctionScope.Current);
        return result is null
            ? NullValue.Instance
            : NativeTypeAdapter.Instance.NativeToValue(result);
    }

    private static object? UnwrapCelValue(CelValue val) => UnwrapNative(val.ToNative());

    private static object? UnwrapNative(object? native)
    {
        switch (native)
        {
            case null:
                return null;
            case CelValue cv:
                return UnwrapNative(cv.ToNative());
            case IDictionary dict:
            {
                var clrMap = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (DictionaryEntry entry in dict)
                {
                    var keyStr = UnwrapNative(entry.Key)?.ToString();
                    if (keyStr is not null)
                    {
                        clrMap[keyStr] = UnwrapNative(entry.Value);
                    }
                }

                return clrMap;
            }
            case IEnumerable seq and not string and not byte[]:
            {
                var clrList = new List<object?>();
                foreach (var item in seq)
                {
                    clrList.Add(UnwrapNative(item));
                }

                return clrList;
            }
            case uint u:
                return (long)u;
            case ulong ul when ul <= long.MaxValue:
                return (long)ul;
            case int i:
                return (long)i;
            default:
                return native;
        }
    }

    private void ConfigureToleranceAndArithmeticOperators(FunctionRegistry registry)
    {
        // Promote mixed int/double JSON numeric operands cleanly for ODCS-generated expressions (e.g. qty * rate)
        WrapMixedDoubleArithmetic(registry, Operators.Add);
        WrapMixedDoubleArithmetic(registry, Operators.Subtract);
        WrapMixedDoubleArithmetic(registry, Operators.Multiply);
        WrapMixedDoubleArithmetic(registry, Operators.Divide);

        WrapComparisonOperator(registry, Operators.Equals, CelComparisonOp.Equals);
        WrapComparisonOperator(registry, Operators.NotEquals, CelComparisonOp.NotEquals);
        WrapComparisonOperator(registry, Operators.Less, CelComparisonOp.Less);
        WrapComparisonOperator(registry, Operators.LessEquals, CelComparisonOp.LessEquals);
        WrapComparisonOperator(registry, Operators.Greater, CelComparisonOp.Greater);
        WrapComparisonOperator(registry, Operators.GreaterEquals, CelComparisonOp.GreaterEquals);
    }

    private static void WrapMixedDoubleArithmetic(FunctionRegistry registry, string operatorName)
    {
        var original = registry.Find(operatorName);
        if (original is null)
        {
            return;
        }

        registry.Register(operatorName, args =>
        {
            if (args.Length == 2 &&
                (args[0] is DoubleValue || args[1] is DoubleValue) &&
                !(args[0] is DoubleValue && args[1] is DoubleValue) &&
                TryGetDouble(args[0], out var left) &&
                TryGetDouble(args[1], out var right))
            {
                return original([DoubleValue.Of(left), DoubleValue.Of(right)]);
            }

            return original(args);
        });
    }

    private enum CelComparisonOp
    {
        Equals,
        NotEquals,
        Less,
        LessEquals,
        Greater,
        GreaterEquals
    }

    private void WrapComparisonOperator(FunctionRegistry registry, string operatorName, CelComparisonOp op)
    {
        var original = registry.Find(operatorName);
        if (original is null)
        {
            return;
        }

        registry.Register(operatorName, args =>
        {
            if (args.Length != 2)
            {
                return original(args);
            }

            var eps = Math.Max(0d, NumericToleranceScope.Current
                      ?? (_options.CurrencyRoundingTolerance is { } currency
                          ? (double)currency
                          : _options.FloatArtifactEpsilon));

            // Always handle mixed IntValue/DoubleValue numeric comparisons (even when eps == 0)
            // so strict-tolerance schemas do not crash Celly on mixed int/double operands (e.g. 10 == 10.0).
            if ((args[0] is DoubleValue || args[1] is DoubleValue) &&
                TryGetDouble(args[0], out var left) &&
                TryGetDouble(args[1], out var right) &&
                !double.IsNaN(left) && !double.IsNaN(right) &&
                !double.IsInfinity(left) && !double.IsInfinity(right))
            {
                var diff = left - right;
                var result = op switch
                {
                    CelComparisonOp.Equals => Math.Abs(diff) <= eps,
                    CelComparisonOp.NotEquals => Math.Abs(diff) > eps,
                    CelComparisonOp.Greater => diff > eps,
                    CelComparisonOp.GreaterEquals => diff >= -eps,
                    CelComparisonOp.Less => diff < -eps,
                    CelComparisonOp.LessEquals => diff <= eps,
                    _ => false
                };

                return BoolValue.Of(result);
            }

            return original(args);
        });
    }

    private static bool TryGetDouble(CelValue val, out double result)
    {
        switch (val)
        {
            case DoubleValue d:
                result = d.Value;
                return true;
            case IntValue i:
                result = i.Value;
                return true;
            case UintValue u:
                result = u.Value;
                return true;
            default:
                result = 0;
                return false;
        }
    }

    private static string? ExtractExpressionString(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is JsonValue val && val.TryGetValue<string>(out var str))
        {
            return str.Trim();
        }

        if (node is JsonObject obj)
        {
            if (obj.TryGetPropertyValue("expression", out var exprNode) && exprNode is JsonValue ev && ev.TryGetValue<string>(out var es))
            {
                return es.Trim();
            }

            if (obj.TryGetPropertyValue("cel", out var celNode) && celNode is JsonValue cv && cv.TryGetValue<string>(out var cs))
            {
                return cs.Trim();
            }
        }

        return null;
    }

    private static string NormaliseCelExpression(string expression)
    {
        // Rewrite outside single/double-quoted string literals:
        // - "this." -> "self."
        // - "$parent", "$ancestors", "$root", "$index" -> CEL-valid identifiers ("__edc_parent", etc.)
        var input = expression.Trim();
        var sb = new StringBuilder(input.Length + 16);
        var i = 0;
        char? quoteChar = null;

        while (i < input.Length)
        {
            var ch = input[i];

            if (quoteChar.HasValue)
            {
                sb.Append(ch);
                if (ch == '\\' && i + 1 < input.Length)
                {
                    sb.Append(input[i + 1]);
                    i += 2;
                    continue;
                }

                if (ch == quoteChar.Value)
                {
                    quoteChar = null;
                }

                i++;
                continue;
            }

            if (ch is '\'' or '"')
            {
                quoteChar = ch;
                sb.Append(ch);
                i++;
                continue;
            }

            if (ch == '$')
            {
                var prevOk = i == 0 || !IsIdentChar(input[i - 1]);
                if (prevOk)
                {
                    if (MatchesToken(input, i, "$parent"))
                    {
                        sb.Append(ParentAlias);
                        i += "$parent".Length;
                        continue;
                    }

                    if (MatchesToken(input, i, "$ancestors"))
                    {
                        sb.Append(AncestorsAlias);
                        i += "$ancestors".Length;
                        continue;
                    }

                    if (MatchesToken(input, i, "$root"))
                    {
                        sb.Append(RootAlias);
                        i += "$root".Length;
                        continue;
                    }

                    if (MatchesToken(input, i, "$index"))
                    {
                        sb.Append(IndexAlias);
                        i += "$index".Length;
                        continue;
                    }
                }
            }

            // Rewrite standalone word-bounded "this" (not preceded by '.' or ident char) -> "self"
            // so both "this.prop" and "valueFields(this)" compile cleanly in Celly.
            if (ch == 't' && (i == 0 || (!IsIdentChar(input[i - 1]) && input[i - 1] != '.')) &&
                MatchesToken(input, i, "this"))
            {
                sb.Append("self");
                i += "this".Length;
                continue;
            }

            sb.Append(ch);
            i++;
        }

        return sb.ToString();
    }

    private static bool MatchesToken(string input, int index, string token)
    {
        if (!input.AsSpan(index).StartsWith(token, StringComparison.Ordinal))
        {
            return false;
        }

        var end = index + token.Length;
        return end >= input.Length || !IsIdentChar(input[end]);
    }

    private static bool IsIdentChar(char c)
    {
        return char.IsLetterOrDigit(c) || c == '_';
    }

    private static Dictionary<string, object?> BuildBindings(JsonNode enrichedContextNode, JsonNode rootNode)
    {
        var scope = RuleFunctionScope.Current;
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);

        if (scope is not null && (scope.UseCleanTargetBindings || scope.CurrentTargetNode is not null))
        {
            var cleanTarget = scope.CurrentTargetNode ?? enrichedContextNode;
            var rootCel = GetOrCreateRootCelValue(scope, rootNode, out var rootClr);
            var cachedTarget = GetOrCreateTargetCelValue(scope, cleanTarget);

            if (scope.UseCleanTargetBindings)
            {
                // Clean target mode (opted in by dialect context initializer): keep `this` (`self`) cleanly scoped
                // to the target node (no leaked root/ambient keys) and reuse pre-converted root/shared CelValues.
                if (cachedTarget.Map is not null)
                {
                    foreach (var (k, v) in cachedTarget.Map)
                    {
                        dict[k] = v;
                    }
                }

                dict["self"] = cachedTarget.Cel;
                dict["item"] = cachedTarget.Cel;
                dict["root"] = rootCel;
                dict[RootAlias] = rootCel;

                if (scope.CurrentEnclosingParent is not null)
                {
                    var parentCel = GetOrCreateSimpleParentCelValue(scope, scope.CurrentEnclosingParent);
                    dict["parent"] = parentCel;
                    dict[ParentAlias] = parentCel;
                }

                if (scope.AmbientContext is { Count: > 0 })
                {
                    var ambientCelMap = GetOrCreateAmbientCelMap(scope);
                    foreach (var (k, v) in ambientCelMap)
                    {
                        dict[k] = v;
                    }
                }

                AddExtraBindings(dict, scope, rootClr, rootCel);
                return dict;
            }

            // Shared zero-clone binding mode for all non-dialect CEL rules: avoids O(N*S) deep-cloning
            // of rootNode & ambientContext per array item while preserving full semantic parity with
            // RuleTargetResolver.CreateEnrichedContextNode (root fallback, childFocus, $parent chain,
            // $ancestors, $root, $index, ambient overrides, and target enrichers).
            var rootTopLevel = GetOrCreateRootTopLevelCelMap(scope, rootNode);
            if (!ReferenceEquals(cleanTarget, rootNode))
            {
                foreach (var (k, v) in rootTopLevel)
                {
                    dict[k] = v;
                }
            }

            if (cachedTarget.Map is not null)
            {
                foreach (var (k, v) in cachedTarget.Map)
                {
                    dict[k] = v;
                }
            }

            if (scope.CurrentChildFocusNode is JsonObject childObj &&
                !ReferenceEquals(cleanTarget, childObj))
            {
                var childCached = GetOrCreateTargetCelValue(scope, childObj);
                if (childCached.Map is not null)
                {
                    foreach (var (k, v) in childCached.Map)
                    {
                        dict[k] = v;
                    }
                }
            }

            if (scope.TargetEnrichers is { Count: > 0 } && cleanTarget is JsonObject)
            {
                var enricherAdditions = GetOrComputeTargetEnricherAdditions(scope, cleanTarget, scope.CurrentChildFocusNode, rootNode);
                if (enricherAdditions is not null)
                {
                    foreach (var (k, v) in enricherAdditions)
                    {
                        dict[k] = v;
                    }
                }
            }

            var parentChainCel = BuildSharedParentChainCelValue(scope, scope.CurrentAncestors, rootNode, rootCel);
            dict[ParentAlias] = parentChainCel;
            dict[AncestorsAlias] = BuildSharedAncestorsCelValue(scope, scope.CurrentAncestors, rootNode);
            dict[RootAlias] = rootCel;
            dict["root"] = rootCel;
            if (scope.CurrentIndex.HasValue)
            {
                dict[IndexAlias] = IntValue.Of(scope.CurrentIndex.Value);
            }

            if (scope.AmbientContext is { Count: > 0 })
            {
                var ambientCelMap = GetOrCreateAmbientCelMap(scope);
                foreach (var (k, v) in ambientCelMap)
                {
                    dict[k] = v;
                }
            }

            // Build `self`/`item` as a shallow map over the already-shared CelValue entries (no deep cloning).
            var selfSnapshot = new Dictionary<string, object?>(dict, StringComparer.Ordinal);
            var selfCel = NativeTypeAdapter.Instance.NativeToValue(selfSnapshot);
            dict["self"] = selfCel;
            dict["item"] = selfCel;

            AddExtraBindings(dict, scope, rootClr, rootCel);
            return dict;
        }

        if (enrichedContextNode is JsonObject obj)
        {
            foreach (var (key, value) in obj)
            {
                dict[MapBindingKey(key)] = ConvertJsonNodeToClr(value);
            }
        }

        var legacySelfValue = ConvertJsonNodeToClr(enrichedContextNode);
        dict["self"] = legacySelfValue;
        dict["item"] = legacySelfValue;
        dict["root"] = scope?.CachedRootClr ?? ConvertJsonNodeToClr(rootNode);

        if (!dict.ContainsKey(RootAlias))
        {
            dict[RootAlias] = dict["root"];
        }

        if (scope is not null)
        {
            foreach (var (k, v) in scope.ExtraBindings)
            {
                dict[k] = v;
            }
        }

        return dict;
    }

    private static void AddExtraBindings(
        Dictionary<string, object?> dict,
        RuleFunctionExecutionContext scope,
        object? rootClr,
        CelValue rootCel)
    {
        foreach (var (k, v) in scope.ExtraBindings)
        {
            if (scope.RootAliasBindingKeys.Contains(k) && ReferenceEquals(v, rootClr))
            {
                dict[k] = rootCel;
            }
            else if (v is not null && scope.SharedCachedBindingKeys.Contains(k))
            {
                dict[k] = SharedCelValueCache.GetValue(v, static obj => NativeTypeAdapter.Instance.NativeToValue(obj));
            }
            else
            {
                dict[k] = v;
            }
        }
    }

    private static CelValue GetOrCreateRootCelValue(
        RuleFunctionExecutionContext scope,
        JsonNode rootNode,
        out object? rootClr)
    {
        rootClr = scope.CachedRootClr ?? JsonNodeClrConverter.ToClr(rootNode, MapBindingKey);
        scope.CachedRootClr = rootClr;
        if (rootClr is null)
        {
            return NullValue.Instance;
        }

        if (!scope.TryGetState<CelValue>(CelRootCacheStateKey, out var cachedRootCel) || cachedRootCel is null)
        {
            cachedRootCel = NativeTypeAdapter.Instance.NativeToValue(rootClr);
            scope.State[CelRootCacheStateKey] = cachedRootCel;
        }

        return cachedRootCel;
    }

    private static Dictionary<string, CelValue> GetOrCreateRootTopLevelCelMap(
        RuleFunctionExecutionContext scope,
        JsonNode rootNode)
    {
        if (scope.TryGetState<Dictionary<string, CelValue>>(CelRootTopLevelMapStateKey, out var cached) &&
            cached is not null)
        {
            return cached;
        }

        var map = new Dictionary<string, CelValue>(StringComparer.Ordinal);
        if (rootNode is JsonObject rootObj)
        {
            foreach (var (key, value) in rootObj)
            {
                if (value is not null)
                {
                    var clr = JsonNodeClrConverter.ToClr(value, MapBindingKey);
                    map[MapBindingKey(key)] = clr is null
                        ? NullValue.Instance
                        : NativeTypeAdapter.Instance.NativeToValue(clr);
                }
            }
        }

        scope.State[CelRootTopLevelMapStateKey] = map;
        return map;
    }

    private static Dictionary<string, CelValue> GetOrCreateAmbientCelMap(RuleFunctionExecutionContext scope)
    {
        if (scope.TryGetState<Dictionary<string, CelValue>>(CelAmbientMapStateKey, out var cached) &&
            cached is not null)
        {
            return cached;
        }

        var map = new Dictionary<string, CelValue>(scope.AmbientContext?.Count ?? 0, StringComparer.Ordinal);
        if (scope.AmbientContext is not null)
        {
            foreach (var (k, v) in scope.AmbientContext)
            {
                if (v is not null)
                {
                    var clr = JsonNodeClrConverter.ToClr(v, MapBindingKey);
                    map[MapBindingKey(k)] = clr is null
                        ? NullValue.Instance
                        : NativeTypeAdapter.Instance.NativeToValue(clr);
                }
            }
        }

        scope.State[CelAmbientMapStateKey] = map;
        return map;
    }

    private static CachedTargetValue GetOrCreateTargetCelValue(
        RuleFunctionExecutionContext scope,
        JsonNode targetNode)
    {
        if (!scope.TryGetState<Dictionary<JsonNode, CachedTargetValue>>(CelTargetCacheStateKey, out var targetCache) ||
            targetCache is null)
        {
            targetCache = new Dictionary<JsonNode, CachedTargetValue>(ReferenceEqualityComparer.Instance);
            scope.State[CelTargetCacheStateKey] = targetCache;
        }

        if (targetCache.TryGetValue(targetNode, out var cached))
        {
            return cached;
        }

        var clr = JsonNodeClrConverter.ToClr(targetNode, MapBindingKey);
        var cel = clr is null ? NullValue.Instance : NativeTypeAdapter.Instance.NativeToValue(clr);
        var map = clr as Dictionary<string, object?>;
        var entry = new CachedTargetValue(cel, map);
        targetCache[targetNode] = entry;
        return entry;
    }

    private static CelValue GetOrCreateSimpleParentCelValue(
        RuleFunctionExecutionContext scope,
        JsonNode parentNode)
    {
        if (!scope.TryGetState<Dictionary<JsonNode, CelValue>>(CelParentCacheStateKey, out var parentCache) ||
            parentCache is null)
        {
            parentCache = new Dictionary<JsonNode, CelValue>(ReferenceEqualityComparer.Instance);
            scope.State[CelParentCacheStateKey] = parentCache;
        }

        if (!parentCache.TryGetValue(parentNode, out var parentCel))
        {
            var parentClr = JsonNodeClrConverter.ToClr(parentNode, MapBindingKey);
            parentCel = parentClr is null
                ? NullValue.Instance
                : NativeTypeAdapter.Instance.NativeToValue(parentClr);
            parentCache[parentNode] = parentCel;
        }

        return parentCel;
    }

    private static CelValue BuildSharedParentChainCelValue(
        RuleFunctionExecutionContext scope,
        IReadOnlyList<JsonNode>? ancestors,
        JsonNode rootNode,
        CelValue rootCel)
    {
        if (ancestors is not { Count: > 0 })
        {
            return NullValue.Instance;
        }

        var immediateParent = ancestors[^1];
        if (ancestors.Count == 1 && ReferenceEquals(immediateParent, rootNode))
        {
            return rootCel;
        }

        if (!scope.TryGetState<Dictionary<JsonNode, CelValue>>(CelParentChainCacheStateKey, out var chainCache) ||
            chainCache is null)
        {
            chainCache = new Dictionary<JsonNode, CelValue>(ReferenceEqualityComparer.Instance);
            scope.State[CelParentChainCacheStateKey] = chainCache;
        }

        if (chainCache.TryGetValue(immediateParent, out var cachedChain))
        {
            return cachedChain;
        }

        CelValue? currentParent = null;
        for (var i = 0; i < ancestors.Count; i++)
        {
            var ancestor = ancestors[i];
            if (i == 0 && ReferenceEquals(ancestor, rootNode))
            {
                currentParent = rootCel;
                continue;
            }

            if (ancestor is JsonObject && currentParent is not null)
            {
                var ancCached = GetOrCreateTargetCelValue(scope, ancestor);
                var shallowMap = ancCached.Map is not null
                    ? new Dictionary<string, object?>(ancCached.Map, StringComparer.Ordinal)
                    : new Dictionary<string, object?>(StringComparer.Ordinal);
                shallowMap[ParentAlias] = currentParent;
                currentParent = NativeTypeAdapter.Instance.NativeToValue(shallowMap);
            }
            else
            {
                currentParent = GetOrCreateTargetCelValue(scope, ancestor).Cel;
            }
        }

        var resolved = currentParent ?? NullValue.Instance;
        chainCache[immediateParent] = resolved;
        return resolved;
    }

    private static CelValue BuildSharedAncestorsCelValue(
        RuleFunctionExecutionContext scope,
        IReadOnlyList<JsonNode>? ancestors,
        JsonNode rootNode)
    {
        if (ancestors is not { Count: > 0 })
        {
            return NativeTypeAdapter.Instance.NativeToValue(Array.Empty<object?>());
        }

        var list = new List<object?>(ancestors.Count);
        foreach (var ancestor in ancestors)
        {
            if (!ReferenceEquals(ancestor, rootNode))
            {
                list.Add(GetOrCreateTargetCelValue(scope, ancestor).Cel);
            }
        }

        return NativeTypeAdapter.Instance.NativeToValue(list);
    }

    private static Dictionary<string, CelValue>? GetOrComputeTargetEnricherAdditions(
        RuleFunctionExecutionContext scope,
        JsonNode targetNode,
        JsonNode? childFocusNode,
        JsonNode rootNode)
    {
        if (scope.TargetEnrichers is not { Count: > 0 } || targetNode is not JsonObject targetObj)
        {
            return null;
        }

        if (!scope.TryGetState<Dictionary<JsonNode, Dictionary<string, CelValue>?>>(CelEnrichedSelfCacheStateKey, out var cache) ||
            cache is null)
        {
            cache = new Dictionary<JsonNode, Dictionary<string, CelValue>?>(ReferenceEqualityComparer.Instance);
            scope.State[CelEnrichedSelfCacheStateKey] = cache;
        }

        if (cache.TryGetValue(targetNode, out var cached))
        {
            return cached;
        }

        var probe = targetObj.DeepClone() as JsonObject ?? new JsonObject();
        var originalKeys = new HashSet<string>(targetObj.Select(kvp => kvp.Key), StringComparer.Ordinal);
        foreach (var enricher in scope.TargetEnrichers)
        {
            enricher.EnrichTargetContext(probe, childFocusNode, rootNode);
        }

        Dictionary<string, CelValue>? additions = null;
        foreach (var (key, value) in probe)
        {
            if (!originalKeys.Contains(key) && value is not null)
            {
                additions ??= new Dictionary<string, CelValue>(StringComparer.Ordinal);
                var clr = JsonNodeClrConverter.ToClr(value, MapBindingKey);
                additions[MapBindingKey(key)] = clr is null
                    ? NullValue.Instance
                    : NativeTypeAdapter.Instance.NativeToValue(clr);
            }
        }

        cache[targetNode] = additions;
        return additions;
    }

    private static string MapBindingKey(string key)
    {
        return key switch
        {
            "$parent" => ParentAlias,
            "$ancestors" => AncestorsAlias,
            "$root" => RootAlias,
            "$index" => IndexAlias,
            _ => key
        };
    }

    private static object? ConvertJsonNodeToClr(JsonNode? node)
    {
        return JsonNodeClrConverter.ToClr(node, MapBindingKey);
    }
}
