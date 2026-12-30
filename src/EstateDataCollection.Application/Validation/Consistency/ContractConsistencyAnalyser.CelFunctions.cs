using System.Text.RegularExpressions;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Validation.Consistency;

public sealed partial class ContractConsistencyAnalyser
{
    private static readonly HashSet<string> StandardCelFunctions = new(StringComparer.Ordinal)
    {
        "has", "size", "int", "uint", "double", "string", "bool", "bytes",
        "timestamp", "duration", "type", "dyn", "list", "map",
        "all", "exists", "exists_one", "filter", "map",
        "contains", "startsWith", "endsWith", "matches",
        "getFullYear", "getMonth", "getDate", "getDayOfMonth", "getDayOfWeek", "getDayOfYear",
        "getHours", "getMinutes", "getSeconds", "getMilliseconds"
    };

    /// <summary>
    /// Dynamically validates free CEL function calls and argument arities against <c>IRuleFunctionRegistry</c>
    /// and the standard CEL stdlib. Shared by both core structural CEL rules and pluggable contract dialects.
    /// </summary>
    private void ValidateCelFunctionCalls(
        string rawExpr,
        string ruleId,
        string propertyPath,
        Action<RuleSeverity, string, string, string?, IReadOnlyDictionary<string, object?>?> addFinding)
    {
        var masked = MaskStringLiterals(rawExpr, out _);

        foreach (Match callMatch in CelFunctionCallRegex().Matches(masked))
        {
            var name = callMatch.Groups["name"].Value;
            var openParenIdx = callMatch.Index + callMatch.Length - 1;
            var isMethodCall = callMatch.Index > 0 && masked[callMatch.Index - 1] == '.';

            if (StandardCelFunctions.Contains(name))
            {
                continue;
            }

            if (isMethodCall)
            {
                continue;
            }

            if (!_functionRegistry.TryGetFunction("cel", name, out var fn) || fn is null)
            {
                addFinding(
                    RuleSeverity.Error,
                    propertyPath,
                    $"Rule '{ruleId}' calls unknown CEL function '{name}(...)' not present in CEL stdlib or registered built-in rule functions.",
                    ruleId,
                    new Dictionary<string, object?>
                    {
                        ["check"] = "unknown_function",
                        ["functionName"] = name
                    });
                continue;
            }

            if (TryCountCallArguments(masked, openParenIdx, out var argCount) &&
                (argCount < fn.Descriptor.MinArity || argCount > fn.Descriptor.MaxArity))
            {
                addFinding(
                    RuleSeverity.Error,
                    propertyPath,
                    $"Rule '{ruleId}' calls '{name}(...)' with {argCount} argument(s), but '{name}' expects {fn.Descriptor.MinArity}..{fn.Descriptor.MaxArity}.",
                    ruleId,
                    new Dictionary<string, object?>
                    {
                        ["check"] = "invalid_function_arity",
                        ["functionName"] = name,
                        ["actualArity"] = argCount,
                        ["minArity"] = fn.Descriptor.MinArity,
                        ["maxArity"] = fn.Descriptor.MaxArity
                    });
            }
        }
    }

    private static bool TryCountCallArguments(string maskedExpr, int openParenIdx, out int argCount)
    {
        argCount = 0;
        if (openParenIdx < 0 || openParenIdx >= maskedExpr.Length || maskedExpr[openParenIdx] != '(')
        {
            return false;
        }

        var parenDepth = 1;
        var bracketDepth = 0;
        var braceDepth = 0;
        var hasContent = false;
        var commas = 0;

        for (var i = openParenIdx + 1; i < maskedExpr.Length; i++)
        {
            var ch = maskedExpr[i];
            switch (ch)
            {
                case '(':
                    parenDepth++;
                    hasContent = true;
                    break;
                case ')':
                    parenDepth--;
                    if (parenDepth == 0)
                    {
                        argCount = hasContent ? commas + 1 : 0;
                        return true;
                    }
                    break;
                case '[':
                    bracketDepth++;
                    hasContent = true;
                    break;
                case ']':
                    bracketDepth = Math.Max(0, bracketDepth - 1);
                    break;
                case '{':
                    braceDepth++;
                    hasContent = true;
                    break;
                case '}':
                    braceDepth = Math.Max(0, braceDepth - 1);
                    break;
                case ',' when parenDepth == 1 && bracketDepth == 0 && braceDepth == 0:
                    commas++;
                    break;
                default:
                    if (!char.IsWhiteSpace(ch))
                    {
                        hasContent = true;
                    }
                    break;
            }
        }

        return false;
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9_$])(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex CelFunctionCallRegex();
}
