using System.Collections;
using System.Collections.Concurrent;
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
    private const string CelParentCacheStateKey = "cel:parentCache";

    private static readonly ConditionalWeakTable<object, CelValue> SharedCelValueCache = new();

    private readonly ValidationOptions _options;
    private readonly IRuleFunctionRegistry _functionRegistry;
    private readonly CelEnv _env;
    private readonly ConcurrentDictionary<string, CelProgram> _compiledCache = new(StringComparer.Ordinal);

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
            var normalized = NormaliseCelExpression(exprText);
            _ = _compiledCache.GetOrAdd(normalized, expr => _env.Compile(expr));
            return [];
        }
        catch (Exception ex)
        {
            return [new ValidationMessage(typeof(CelQualityEngine), ruleId, WorkflowMessages.InvalidCelSyntax(ex.Message), source: ValidationSources.Rule, ruleId: ruleId)];
        }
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
            var normalized = NormaliseCelExpression(exprText);
            var program = _compiledCache.GetOrAdd(normalized, expr => _env.Compile(expr));

            var bindings = BuildBindings(enrichedContextNode, rootNode);
            var activation = new MapActivation(bindings, NativeTypeAdapter.Instance);
            var limits = new EvalLimits
            {
                MaxIterations = _options.CelMaxIterations > 0 ? _options.CelMaxIterations : 10_000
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

            var eps = NumericToleranceScope.Current
                      ?? (_options.CurrencyRoundingTolerance is { } currency
                          ? (double)currency
                          : _options.FloatArtifactEpsilon);

            if (eps <= 0)
            {
                return original(args);
            }

            // Apply automatic epsilon tolerance whenever at least one operand is a floating-point DoubleValue
            // and both operands are numeric (so integer == integer stays exact).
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

        if (scope is { UseCleanTargetBindings: true })
        {
            // Clean target mode (opted in by dialect context initializer): keep `this` (`self`) cleanly scoped
            // to the target node (no leaked root/ambient keys) and reuse pre-converted root/shared CelValues.
            var cleanTarget = scope.CurrentTargetNode ?? enrichedContextNode;
            var selfValue = JsonNodeClrConverter.ToClr(cleanTarget, MapBindingKey);

            if (selfValue is Dictionary<string, object?> selfMap)
            {
                foreach (var (k, v) in selfMap)
                {
                    dict[k] = v;
                }
            }

            dict["self"] = selfValue;
            dict["item"] = selfValue;

            var rootClr = scope.CachedRootClr ?? JsonNodeClrConverter.ToClr(rootNode, MapBindingKey);
            scope.CachedRootClr = rootClr;
            object? rootBinding = rootClr;
            if (rootClr is not null)
            {
                if (!scope.TryGetState<CelValue>(CelRootCacheStateKey, out var cachedRootCel) || cachedRootCel is null)
                {
                    cachedRootCel = NativeTypeAdapter.Instance.NativeToValue(rootClr);
                    scope.State[CelRootCacheStateKey] = cachedRootCel;
                }

                rootBinding = cachedRootCel;
            }

            dict["root"] = rootBinding;
            dict[RootAlias] = rootBinding;

            if (scope.CurrentEnclosingParent is not null)
            {
                if (!scope.TryGetState<Dictionary<JsonNode, CelValue>>(CelParentCacheStateKey, out var parentCache) || parentCache is null)
                {
                    parentCache = new Dictionary<JsonNode, CelValue>(ReferenceEqualityComparer.Instance);
                    scope.State[CelParentCacheStateKey] = parentCache;
                }

                if (!parentCache.TryGetValue(scope.CurrentEnclosingParent, out var parentCel))
                {
                    var parentClr = JsonNodeClrConverter.ToClr(scope.CurrentEnclosingParent, MapBindingKey);
                    parentCel = parentClr is null
                        ? NullValue.Instance
                        : NativeTypeAdapter.Instance.NativeToValue(parentClr);
                    parentCache[scope.CurrentEnclosingParent] = parentCel;
                }

                dict["parent"] = parentCel;
                dict[ParentAlias] = parentCel;
            }

            if (scope.AmbientContext is { Count: > 0 })
            {
                scope.CachedAmbientClr ??= ConvertAmbientDictionary(scope.AmbientContext);
                foreach (var (k, v) in scope.CachedAmbientClr)
                {
                    dict[k] = v;
                }
            }

            foreach (var (k, v) in scope.ExtraBindings)
            {
                if (scope.RootAliasBindingKeys.Contains(k) && ReferenceEquals(v, rootClr))
                {
                    dict[k] = rootBinding;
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

    private static Dictionary<string, object?> ConvertAmbientDictionary(IReadOnlyDictionary<string, JsonNode?> ambient)
    {
        var map = new Dictionary<string, object?>(ambient.Count, StringComparer.Ordinal);
        foreach (var (k, v) in ambient)
        {
            if (v is not null)
            {
                map[MapBindingKey(k)] = JsonNodeClrConverter.ToClr(v, MapBindingKey);
            }
        }

        return map;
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
        if (node is null)
        {
            return null;
        }

        if (node is JsonValue val)
        {
            if (val.TryGetValue<JsonElement>(out var element))
            {
                return element.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Null or JsonValueKind.Undefined => null,
                    JsonValueKind.Number when element.TryGetInt64(out var l) => l,
                    JsonValueKind.Number when element.TryGetDouble(out var d) => d,
                    JsonValueKind.String => element.GetString(),
                    _ => val.ToString()
                };
            }

            if (val.TryGetValue<bool>(out var b))
            {
                return b;
            }

            if (val.TryGetValue<long>(out var lVal))
            {
                return lVal;
            }

            if (val.TryGetValue<int>(out var iVal))
            {
                return (long)iVal;
            }

            if (val.TryGetValue<double>(out var dVal))
            {
                return dVal;
            }

            if (val.TryGetValue<decimal>(out var decVal))
            {
                return (double)decVal;
            }

            if (val.TryGetValue<string>(out var sVal))
            {
                return sVal;
            }

            return val.ToString();
        }

        if (node is JsonArray arr)
        {
            var list = new List<object?>(arr.Count);
            foreach (var item in arr)
            {
                list.Add(ConvertJsonNodeToClr(item));
            }
            return list;
        }

        if (node is JsonObject obj)
        {
            var map = new Dictionary<string, object?>(obj.Count, StringComparer.Ordinal);
            foreach (var (k, v) in obj)
            {
                map[MapBindingKey(k)] = ConvertJsonNodeToClr(v);
            }
            return map;
        }

        return null;
    }
}
