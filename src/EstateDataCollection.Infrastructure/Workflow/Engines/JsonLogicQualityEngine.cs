using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Validation.Functions;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using Json.Logic;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Infrastructure.Workflow.Engines;

public sealed class JsonLogicQualityEngine : IQualityRuleEngine
{
    private const int MaxAstDepth = 64;
    private const int MaxNormalizedAstCacheEntries = 8_192;
    private static readonly TimeSpan NormalizedAstCacheSlidingExpiration = TimeSpan.FromMinutes(30);

    private static readonly object RegistryLock = new();
    private static readonly AsyncLocal<IRuleFunctionRegistry?> ActiveFunctionRegistry = new();
    private static bool _toleranceHandlersInstalled;

    public static readonly WorkflowEngineDescriptor EngineDescriptor = new(
        EngineId: "jsonlogic",
        DisplayName: WorkflowMessages.JsonLogicDisplayName,
        Kind: ValidationEngineKinds.QualityRule,
        Description: WorkflowMessages.JsonLogicDescription);

    private sealed record CachedJsonLogicAst(JsonNode NormalizedNode, bool NeedsContextBinding);

    private readonly ValidationOptions _options;
    private readonly IRuleFunctionRegistry _functionRegistry;
    private readonly MemoryCache _normalizedAstCache = new(new MemoryCacheOptions { SizeLimit = MaxNormalizedAstCacheEntries });
    private readonly ConditionalWeakTable<JsonNode, CachedJsonLogicAst> _nodeAstCache = new();

    static JsonLogicQualityEngine()
    {
        EnsureToleranceComparisonHandlers();
    }

    [ActivatorUtilitiesConstructor]
    public JsonLogicQualityEngine(
        IOptions<ValidationOptions> options,
        IRuleFunctionRegistry? functionRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _functionRegistry = functionRegistry ?? RuleFunctionRegistry.Default;
        EnsureRegisteredBuiltInFunctions(_functionRegistry);
    }

    public string EngineName => EngineDescriptor.EngineId;

    public WorkflowEngineDescriptor Descriptor => EngineDescriptor;

    public IReadOnlyList<ValidationMessage> ValidateSyntax(BusinessRule rule, string ruleId)
    {
        var assertion = rule.EffectiveAssertion;
        if (assertion is null)
        {
            return [new ValidationMessage(typeof(JsonLogicQualityEngine), ruleId, WorkflowMessages.JsonLogicAssertionRequired, source: ValidationSources.Rule, ruleId: ruleId)];
        }

        if (assertion is not JsonObject)
        {
            return [new ValidationMessage(typeof(JsonLogicQualityEngine), ruleId, WorkflowMessages.JsonLogicImplementationMustBeObject, source: ValidationSources.Rule, ruleId: ruleId)];
        }

        try
        {
            var normalized = NormaliseRuleNode(assertion);
            var logicRule = JsonSerializer.Deserialize<Rule>(normalized.ToJsonString());
            if (logicRule is null)
            {
                return [new ValidationMessage(typeof(JsonLogicQualityEngine), ruleId, WorkflowMessages.JsonLogicParseFailed, source: ValidationSources.Rule, ruleId: ruleId)];
            }

            return [];
        }
        catch (Exception ex)
        {
            return [new ValidationMessage(typeof(JsonLogicQualityEngine), ruleId, WorkflowMessages.InvalidJsonLogicSyntax(ex.Message), source: ValidationSources.Rule, ruleId: ruleId)];
        }
    }

    public Result<bool> Evaluate(BusinessRule rule, JsonNode enrichedContextNode, JsonNode rootNode)
    {
        var assertion = rule.EffectiveAssertion;
        if (assertion is null)
        {
            return true;
        }

        try
        {
            var cached = GetOrNormalizeAst(assertion);

            // Bind dynamic string/timestamp comparisons and .length properties only when the AST contains them.
            var boundAst = cached.NeedsContextBinding
                ? BindContextAwareOperations(cached.NormalizedNode, enrichedContextNode)
                : cached.NormalizedNode;

            var effectiveEpsilon = NumericToleranceScope.Current
                                   ?? (_options.CurrencyRoundingTolerance is { } currency
                                       ? (double)currency
                                       : _options.FloatArtifactEpsilon);

            using var _ = NumericToleranceScope.Push(effectiveEpsilon);
            var previousRegistry = ActiveFunctionRegistry.Value;
            ActiveFunctionRegistry.Value = _functionRegistry;
            try
            {
                var evalResult = Json.Logic.JsonLogic.Apply(boundAst, enrichedContextNode);
                return IsTruthy(evalResult);
            }
            finally
            {
                ActiveFunctionRegistry.Value = previousRegistry;
            }
        }
        catch (Exception ex)
        {
            return Error.Validation(ErrorCodes.SchemaVerificationFailed, WorkflowMessages.RuleEvaluationFailed(rule.Id, ex.Message));
        }
    }

    private CachedJsonLogicAst GetOrNormalizeAst(JsonNode assertion)
    {
        if (_nodeAstCache.TryGetValue(assertion, out var byRef))
        {
            return byRef;
        }

        var rawKey = assertion.ToJsonString();
        if (!_normalizedAstCache.TryGetValue(rawKey, out CachedJsonLogicAst? cached) || cached is null)
        {
            var normalized = NormaliseRuleNode(assertion, out var needsContextBinding);
            cached = new CachedJsonLogicAst(normalized, needsContextBinding);
            _normalizedAstCache.Set(
                rawKey,
                cached,
                new MemoryCacheEntryOptions
                {
                    Size = 1,
                    SlidingExpiration = NormalizedAstCacheSlidingExpiration
                });
        }

        _nodeAstCache.AddOrUpdate(assertion, cached);
        return cached;
    }

    private static void EnsureToleranceComparisonHandlers()
    {
        lock (RegistryLock)
        {
            if (_toleranceHandlersInstalled)
            {
                return;
            }

            WrapOperator("==", ComparisonOperator.Equals);
            WrapOperator("===", ComparisonOperator.Equals);
            WrapOperator("!=", ComparisonOperator.NotEquals);
            WrapOperator("!==", ComparisonOperator.NotEquals);
            WrapOperator("<", ComparisonOperator.LessThan);
            WrapOperator("<=", ComparisonOperator.LessThanOrEqual);
            WrapOperator(">", ComparisonOperator.MoreThan);
            WrapOperator(">=", ComparisonOperator.MoreThanOrEqual);

            _toleranceHandlersInstalled = true;
        }
    }

    private static void WrapOperator(string opSymbol, ComparisonOperator opKind)
    {
        var existing = RuleRegistry.GetHandler(opSymbol);
        if (existing is null or ToleranceComparisonRule)
        {
            return;
        }

        RuleRegistry.AddRule(opSymbol, new ToleranceComparisonRule(opKind, existing));
    }

    private static void EnsureRegisteredBuiltInFunctions(IRuleFunctionRegistry registry)
    {
        lock (RegistryLock)
        {
            foreach (var fn in registry.GetFunctionsForEngine(EngineDescriptor.EngineId))
            {
                if (RuleRegistry.GetHandler(fn.Descriptor.Name) is not null)
                {
                    continue;
                }

                // Register a stateless dispatcher keyed by name that resolves against the current
                // engine instance's IRuleFunctionRegistry (avoiding cross-container/test registry leakage).
                RuleRegistry.AddRule(fn.Descriptor.Name, new RuleFunctionJsonLogicAdapter(fn.Descriptor.Name));
            }
        }
    }

    private sealed class RuleFunctionJsonLogicAdapter(string functionName) : IRule
    {
        public JsonNode? Apply(JsonNode? args, EvaluationContext context)
        {
            var activeRegistry = ActiveFunctionRegistry.Value ?? RuleFunctionRegistry.Default;
            if (!activeRegistry.TryGetFunction(EngineDescriptor.EngineId, functionName, out var function) ||
                function is null)
            {
                throw new InvalidOperationException(
                    $"Function '{functionName}' is not registered for engine '{EngineDescriptor.EngineId}' in the active registry.");
            }

            var evaluatedArgs = new List<object?>();
            if (args is JsonArray arr)
            {
                foreach (var item in arr)
                {
                    var evalNode = Json.Logic.JsonLogic.Apply(item, context);
                    evaluatedArgs.Add(JsonNodeClrConverter.ToClr(evalNode));
                }
            }
            else if (args is not null)
            {
                var evalNode = Json.Logic.JsonLogic.Apply(args, context);
                evaluatedArgs.Add(JsonNodeClrConverter.ToClr(evalNode));
            }

            var desc = function.Descriptor;
            if (evaluatedArgs.Count < desc.MinArity ||
                (desc.MaxArity >= 0 && evaluatedArgs.Count > desc.MaxArity))
            {
                throw new ArgumentException(
                    $"Function '{functionName}' expects between {desc.MinArity} and {(desc.MaxArity < 0 ? "unbounded" : desc.MaxArity)} argument(s), but received {evaluatedArgs.Count}.");
            }

            var result = function.Invoke(evaluatedArgs, RuleFunctionScope.Current);
            return JsonNodeClrConverter.FromClr(result);
        }
    }

    private enum ComparisonOperator
    {
        Equals,
        NotEquals,
        LessThan,
        LessThanOrEqual,
        MoreThan,
        MoreThanOrEqual
    }

    private sealed class ToleranceComparisonRule(ComparisonOperator op, IRule inner) : IRule
    {
        public JsonNode? Apply(JsonNode? args, EvaluationContext context)
        {
            var eps = NumericToleranceScope.Current;
            if (eps is not > 0 || args is not JsonArray { Count: 2 } arr)
            {
                return inner.Apply(args, context);
            }

            var leftVal = Json.Logic.JsonLogic.Apply(arr[0], context);
            var rightVal = Json.Logic.JsonLogic.Apply(arr[1], context);

            if (!TryGetJsonNumber(leftVal, out var leftDec, out var leftDbl) ||
                !TryGetJsonNumber(rightVal, out var rightDec, out var rightDbl))
            {
                return inner.Apply(args, context);
            }

            bool result;
            if (leftDec.HasValue && rightDec.HasValue &&
                eps.Value <= (double)decimal.MaxValue && eps.Value >= 1e-28)
            {
                var diff = leftDec.Value - rightDec.Value;
                var epsDec = (decimal)eps.Value;
                result = op switch
                {
                    ComparisonOperator.Equals => Math.Abs(diff) <= epsDec,
                    ComparisonOperator.NotEquals => Math.Abs(diff) > epsDec,
                    ComparisonOperator.MoreThan => diff > epsDec,
                    ComparisonOperator.MoreThanOrEqual => diff >= -epsDec,
                    ComparisonOperator.LessThan => diff < -epsDec,
                    ComparisonOperator.LessThanOrEqual => diff <= epsDec,
                    _ => false
                };
            }
            else
            {
                var diff = leftDbl - rightDbl;
                if (double.IsNaN(diff) || double.IsInfinity(diff))
                {
                    return inner.Apply(args, context);
                }

                result = op switch
                {
                    ComparisonOperator.Equals => Math.Abs(diff) <= eps.Value,
                    ComparisonOperator.NotEquals => Math.Abs(diff) > eps.Value,
                    ComparisonOperator.MoreThan => diff > eps.Value,
                    ComparisonOperator.MoreThanOrEqual => diff >= -eps.Value,
                    ComparisonOperator.LessThan => diff < -eps.Value,
                    ComparisonOperator.LessThanOrEqual => diff <= eps.Value,
                    _ => false
                };
            }

            return JsonValue.Create(result);
        }

        private static bool TryGetJsonNumber(JsonNode? node, out decimal? decValue, out double dblValue)
        {
            decValue = null;
            dblValue = 0;

            if (node is not JsonValue jv)
            {
                return false;
            }

            if (jv.TryGetValue<bool>(out _))
            {
                return false;
            }

            if (jv.TryGetValue<JsonElement>(out var element))
            {
                if (element.ValueKind != JsonValueKind.Number)
                {
                    return false;
                }

                if (element.TryGetDecimal(out var elemDec))
                {
                    decValue = elemDec;
                }

                return element.TryGetDouble(out dblValue);
            }

            if (jv.TryGetValue<decimal>(out var d))
            {
                decValue = d;
                dblValue = (double)d;
                return true;
            }

            if (jv.TryGetValue<long>(out var l))
            {
                decValue = l;
                dblValue = l;
                return true;
            }

            if (jv.TryGetValue<int>(out var i))
            {
                decValue = i;
                dblValue = i;
                return true;
            }

            if (jv.TryGetValue<double>(out var dbl))
            {
                dblValue = dbl;
                try
                {
                    if (dbl >= (double)decimal.MinValue && dbl <= (double)decimal.MaxValue)
                    {
                        decValue = Convert.ToDecimal(dbl, CultureInfo.InvariantCulture);
                    }
                }
                catch
                {
                    // Fallback to double comparison
                }
                return true;
            }

            return false;
        }
    }

    private static JsonNode NormaliseRuleNode(JsonNode node, int depth = 0) =>
        NormaliseRuleNode(node, out _, depth);

    private static JsonNode NormaliseRuleNode(JsonNode node, out bool needsContextBinding, int depth = 0)
    {
        if (depth > MaxAstDepth)
        {
            throw new InvalidOperationException(WorkflowMessages.JsonLogicMaxDepthExceeded(MaxAstDepth));
        }

        needsContextBinding = false;

        if (node is JsonObject obj)
        {
            if (obj.Count == 1)
            {
                if (obj.TryGetPropertyValue("var", out var varArg) &&
                    varArg is JsonValue varVal &&
                    varVal.TryGetValue<string>(out var varPath) &&
                    varPath.EndsWith(".length", StringComparison.Ordinal))
                {
                    needsContextBinding = true;
                }
                else if (obj.ContainsKey(">") || obj.ContainsKey(">=") || obj.ContainsKey("<") || obj.ContainsKey("<="))
                {
                    needsContextBinding = true;
                }
            }

            var normalizedObj = new JsonObject();
            foreach (var (key, value) in obj)
            {
                if (key == "!in" && value is not null)
                {
                    normalizedObj["!"] = new JsonObject
                    {
                        ["in"] = NormaliseRuleNode(value, out var childNeeds, depth + 1)
                    };
                    needsContextBinding |= childNeeds;
                }
                else if (value is not null)
                {
                    normalizedObj[key] = NormaliseRuleNode(value, out var childNeeds, depth + 1);
                    needsContextBinding |= childNeeds;
                }
                else
                {
                    normalizedObj[key] = null;
                }
            }
            return normalizedObj;
        }

        if (node is JsonArray arr)
        {
            var normalizedArr = new JsonArray();
            foreach (var item in arr)
            {
                if (item is not null)
                {
                    normalizedArr.Add(NormaliseRuleNode(item, out var childNeeds, depth + 1));
                    needsContextBinding |= childNeeds;
                }
                else
                {
                    normalizedArr.Add(null);
                }
            }
            return normalizedArr;
        }

        return node.DeepClone();
    }

    /// <summary>
    /// Pre-processes a normalized JsonLogic AST against the evaluation context so that:
    /// 1. {"var": "foo.length"} on arrays/strings resolves to integer count/length.
    /// 2. Relational operators (&gt;, &gt;=, &lt;, &lt;=) comparing ISO-8601 timestamps or non-numeric strings
    ///    are converted into comparable numeric values (since Json.Logic only compares numeric values in &gt;, &gt;=, &lt;, &lt;=).
    /// </summary>
    private static JsonNode BindContextAwareOperations(JsonNode node, JsonNode contextNode, int depth = 0)
    {
        if (depth > MaxAstDepth)
        {
            throw new InvalidOperationException(WorkflowMessages.JsonLogicMaxDepthExceeded(MaxAstDepth));
        }

        if (node is JsonObject obj)
        {
            // Handle {"var": "..."} with .length suffix
            if (obj.Count == 1 && obj.TryGetPropertyValue("var", out var varArg) && varArg is JsonValue varVal &&
                varVal.TryGetValue<string>(out var varPath) && varPath.EndsWith(".length", StringComparison.Ordinal))
            {
                var targetPath = varPath[..^".length".Length];
                var resolvedTarget = ResolveVarPath(contextNode, targetPath);
                if (resolvedTarget is JsonArray targetArr)
                {
                    return JsonValue.Create(targetArr.Count);
                }
                if (resolvedTarget is JsonValue targetStrVal && targetStrVal.TryGetValue<string>(out var s))
                {
                    return JsonValue.Create(s.Length);
                }
                if (resolvedTarget is null)
                {
                    return JsonValue.Create(0);
                }
            }

            // Handle relational operators >, >=, <, <= when operands resolve to ISO-8601 timestamps or strings
            if (obj.Count == 1)
            {
                var kvp = obj.First();
                var op = kvp.Key;
                if (op is ">" or ">=" or "<" or "<=" && kvp.Value is JsonArray operands && operands.Count == 2)
                {
                    var leftBound = BindContextAwareOperations(operands[0]!, contextNode, depth + 1);
                    var rightBound = BindContextAwareOperations(operands[1]!, contextNode, depth + 1);

                    var leftStr = TryResolveStringOperand(leftBound, contextNode);
                    var rightStr = TryResolveStringOperand(rightBound, contextNode);

                    if (leftStr is not null && rightStr is not null)
                    {
                        // 1. Try exact ISO-8601 DateTimeOffset comparison without losing sub-second precision
                        if (DateTimeOffset.TryParse(leftStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var leftDt) &&
                            DateTimeOffset.TryParse(rightStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var rightDt))
                        {
                            var dtCmp = leftDt.CompareTo(rightDt);
                            return new JsonObject
                            {
                                [op] = new JsonArray(JsonValue.Create(dtCmp), JsonValue.Create(0))
                            };
                        }

                        // 2. If neither is a plain number, compare strings ordinally
                        if (!double.TryParse(leftStr, NumberStyles.Any, CultureInfo.InvariantCulture, out _) ||
                            !double.TryParse(rightStr, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
                        {
                            var cmp = string.CompareOrdinal(leftStr, rightStr);
                            return new JsonObject
                            {
                                [op] = new JsonArray(JsonValue.Create(cmp), JsonValue.Create(0))
                            };
                        }
                    }

                    return new JsonObject
                    {
                        [op] = new JsonArray(leftBound, rightBound)
                    };
                }
            }

            var boundObj = new JsonObject();
            foreach (var (key, value) in obj)
            {
                boundObj[key] = value is not null ? BindContextAwareOperations(value, contextNode, depth + 1) : null;
            }
            return boundObj;
        }

        if (node is JsonArray arr)
        {
            var boundArr = new JsonArray();
            foreach (var item in arr)
            {
                boundArr.Add(item is not null ? BindContextAwareOperations(item, contextNode, depth + 1) : null);
            }
            return boundArr;
        }

        return node.DeepClone();
    }

    private static string? TryResolveStringOperand(JsonNode operandNode, JsonNode contextNode)
    {
        if (operandNode is JsonValue literalVal && literalVal.TryGetValue<string>(out var literalStr))
        {
            return literalStr;
        }

        if (operandNode is JsonObject varObj && varObj.Count == 1 && varObj.TryGetPropertyValue("var", out var varArg))
        {
            string? path = null;
            if (varArg is JsonValue v && v.TryGetValue<string>(out var s))
            {
                path = s;
            }
            else if (varArg is JsonArray varArr && varArr.Count > 0 && varArr[0] is JsonValue v0 && v0.TryGetValue<string>(out var s0))
            {
                path = s0;
            }

            if (!string.IsNullOrWhiteSpace(path))
            {
                var resolved = ResolveVarPath(contextNode, path);
                if (resolved is JsonValue rv && rv.TryGetValue<string>(out var resolvedStr))
                {
                    return resolvedStr;
                }
            }
        }

        return null;
    }

    private static JsonNode? ResolveVarPath(JsonNode? root, string dotPath)
    {
        if (root is null || string.IsNullOrWhiteSpace(dotPath))
        {
            return root;
        }

        var current = root;
        foreach (var segment in dotPath.Split('.'))
        {
            if (current is JsonObject obj)
            {
                if (!obj.TryGetPropertyValue(segment, out current))
                {
                    return null;
                }
            }
            else if (current is JsonArray arr && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index >= 0 && index < arr.Count)
            {
                current = arr[index];
            }
            else
            {
                return null;
            }
        }

        return current;
    }

    private static bool IsTruthy(JsonNode? node)
    {
        if (node is null)
        {
            return false;
        }

        if (node is JsonValue val)
        {
            if (val.TryGetValue<bool>(out var b))
            {
                return b;
            }

            if (val.TryGetValue<double>(out var num))
            {
                return num != 0;
            }

            if (val.TryGetValue<int>(out var i))
            {
                return i != 0;
            }

            if (val.TryGetValue<long>(out var l))
            {
                return l != 0;
            }

            if (val.TryGetValue<string>(out var s))
            {
                return !string.IsNullOrEmpty(s);
            }
        }

        if (node is JsonArray arr)
        {
            return arr.Count > 0;
        }

        return true;
    }
}
