using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;

namespace EstateDataCollection.Application.Validation.Functions.BuiltIn;

/// <summary>
/// Generic domain-agnostic standard-library rule functions (<c>std-core</c>) usable across all schemas and engines.
/// </summary>
public static class StdCoreFunctions
{
    public const string Category = "std-core";

    public static IReadOnlyList<IBuiltInRuleFunction> CreateAll() =>
    [
        new NotBlankFunction(),
        new CountFunction(),
        new CodesFunction(),
        new PartFunction(),
        new AllOrNonePartsFunction(),
        new IsNumberFunction(),
        new IsIntegerFunction(),
        new IsDateFunction(),
        new DecimalPlacesFunction(),
        new WordCountFunction(),
        new IsUniqueFunction(),
        new MatchesFunction(),
        new SubmissionDateFunction(),
        new YearsAgoFunction()
    ];

    public static bool IsNonBlank(object? value) =>
        value switch
        {
            null => false,
            string s => !string.IsNullOrWhiteSpace(s),
            ICollection<object?> list => list.Count > 0,
            ICollection col => col.Count > 0,
            IDictionary<string, object?> map => map.Count > 0,
            _ => true
        };

    public static string ResolveSubmissionDate(RuleFunctionExecutionContext? context)
    {
        if (!string.IsNullOrWhiteSpace(context?.EffectiveSubmissionDate))
        {
            return context.EffectiveSubmissionDate;
        }

        return DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static List<object?> CoerceToCodesList(object? value)
    {
        if (value is null)
        {
            return [];
        }

        if (value is string s)
        {
            return string.IsNullOrWhiteSpace(s) ? [] : [s];
        }

        if (value is IEnumerable seq and not IDictionary)
        {
            var result = new List<object?>();
            foreach (var item in seq)
            {
                if (item is string itemStr)
                {
                    if (!string.IsNullOrWhiteSpace(itemStr))
                    {
                        result.Add(itemStr);
                    }
                }
                else if (item is not null)
                {
                    result.Add(item);
                }
            }

            return result;
        }

        return [value];
    }
}

public sealed class NotBlankFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "notBlank", StdCoreFunctions.Category, 1, 1, ["value"],
        "True unless the value is null, an empty/whitespace string, an empty list, or an empty map.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context) =>
        StdCoreFunctions.IsNonBlank(args.Count > 0 ? args[0] : null);
}

public sealed class CountFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "count", StdCoreFunctions.Category, 1, 1, ["value"],
        "Number of items in a value (0 if blank, list/map count, or 1 for a non-blank scalar).");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var value = args.Count > 0 ? args[0] : null;
        return value switch
        {
            null => 0L,
            string s => string.IsNullOrWhiteSpace(s) ? 0L : 1L,
            ICollection<object?> list => (long)list.Count,
            ICollection col => (long)col.Count,
            IDictionary<string, object?> map => (long)map.Count,
            _ => 1L
        };
    }
}

public sealed class CodesFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "codes", StdCoreFunctions.Category, 1, 1, ["value"],
        "Normalises a code or list of codes to a list ([] if blank, [code] for a single scalar).");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context) =>
        StdCoreFunctions.CoerceToCodesList(args.Count > 0 ? args[0] : null);
}

public sealed class PartFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "part", StdCoreFunctions.Category, 2, 2, ["composite", "name"],
        "Returns the named part from a composite map value, or null if absent.");

    public object? Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        if (args.Count < 2 || args[1] is not string name || string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (args[0] is IDictionary<string, object?> map && map.TryGetValue(name, out var val))
        {
            return val;
        }

        if (args[0] is IDictionary nonGen && nonGen.Contains(name))
        {
            return nonGen[name];
        }

        return null;
    }
}

public sealed class AllOrNonePartsFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "allOrNoneParts", StdCoreFunctions.Category, 1, 1, ["composite"],
        "True when all parts of a composite map are provided or all are blank.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        if (args.Count == 0 || args[0] is null)
        {
            return true;
        }

        var totalCount = 0;
        var nonBlankCount = 0;

        if (args[0] is IDictionary<string, object?> map)
        {
            if (map.Count == 0)
            {
                return true;
            }

            foreach (var value in map.Values)
            {
                totalCount++;
                if (StdCoreFunctions.IsNonBlank(value))
                {
                    nonBlankCount++;
                }
            }
        }
        else if (args[0] is IDictionary nonGen)
        {
            if (nonGen.Count == 0)
            {
                return true;
            }

            foreach (DictionaryEntry entry in nonGen)
            {
                totalCount++;
                if (StdCoreFunctions.IsNonBlank(entry.Value))
                {
                    nonBlankCount++;
                }
            }
        }
        else
        {
            return true;
        }

        return nonBlankCount == 0 || nonBlankCount == totalCount;
    }
}

public sealed class IsNumberFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "isNumber", StdCoreFunctions.Category, 1, 1, ["value"],
        "True if the value is numeric (integer, decimal/double, or numeric string).");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var value = args.Count > 0 ? args[0] : null;
        return value switch
        {
            long or int or ulong or uint or decimal => true,
            double d => double.IsFinite(d),
            float f => float.IsFinite(f),
            string s => !string.IsNullOrWhiteSpace(s) &&
                        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
                        double.IsFinite(parsed),
            _ => false
        };
    }
}

public sealed class IsIntegerFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "isInteger", StdCoreFunctions.Category, 1, 1, ["value"],
        "True if the value is an integer (whole number).");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var value = args.Count > 0 ? args[0] : null;
        return value switch
        {
            long or int or ulong or uint => true,
            double d => double.IsFinite(d) && Math.Truncate(d) == d,
            decimal dec => decimal.Truncate(dec) == dec,
            string s => !string.IsNullOrWhiteSpace(s) &&
                        long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            _ => false
        };
    }
}

public sealed class IsDateFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "isDate", StdCoreFunctions.Category, 1, 1, ["value"],
        "True if the value is a valid ISO 8601 calendar date (yyyy-MM-dd).");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context) =>
        args.Count > 0 &&
        args[0] is string s &&
        DateOnly.TryParseExact(s.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}

public sealed class DecimalPlacesFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "decimalPlaces", StdCoreFunctions.Category, 1, 1, ["value"],
        "Number of significant decimal places in a number.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        if (args.Count == 0 || args[0] is null or long or int or ulong or uint)
        {
            return 0L;
        }

        decimal decValue;
        switch (args[0])
        {
            case decimal dec:
                decValue = dec;
                break;
            case double d when double.IsFinite(d):
                try
                {
                    decValue = Convert.ToDecimal(d, CultureInfo.InvariantCulture);
                }
                catch (OverflowException)
                {
                    return 0L;
                }
                break;
            case float f when float.IsFinite(f):
                try
                {
                    decValue = Convert.ToDecimal(f, CultureInfo.InvariantCulture);
                }
                catch (OverflowException)
                {
                    return 0L;
                }
                break;
            case string s when decimal.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                decValue = parsed;
                break;
            default:
                return 0L;
        }

        var text = decValue.ToString("G29", CultureInfo.InvariantCulture);
        var dotIndex = text.IndexOf('.');
        if (dotIndex < 0)
        {
            return 0L;
        }

        var frac = text[(dotIndex + 1)..].TrimEnd('0');
        return (long)frac.Length;
    }
}

public sealed class WordCountFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "wordCount", StdCoreFunctions.Category, 1, 1, ["value"],
        "Number of whitespace-separated words in a string.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        if (args.Count == 0 || args[0] is not string s || string.IsNullOrWhiteSpace(s))
        {
            return 0L;
        }

        // Zero-allocation span scan counting whitespace-separated tokens.
        var span = s.AsSpan();
        var count = 0L;
        var inWord = false;
        for (var i = 0; i < span.Length; i++)
        {
            if (char.IsWhiteSpace(span[i]))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                inWord = true;
                count++;
            }
        }

        return count;
    }
}

public sealed class IsUniqueFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "isUnique", StdCoreFunctions.Category, 1, 1, ["list"],
        "True when no non-blank item appears more than once in the list.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        if (args.Count == 0 || args[0] is not IEnumerable seq || args[0] is string)
        {
            return true;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in seq)
        {
            if (!StdCoreFunctions.IsNonBlank(item))
            {
                continue;
            }

            var canonical = CanonicalKey(item!);
            if (!seen.Add(canonical))
            {
                return false;
            }
        }

        return true;
    }

    private static string CanonicalKey(object item)
    {
        return item switch
        {
            string s => "s:" + s.Trim(),
            bool b => b ? "b:true" : "b:false",
            long l => "n:" + l.ToString(CultureInfo.InvariantCulture),
            int i => "n:" + i.ToString(CultureInfo.InvariantCulture),
            ulong ul => "n:" + ul.ToString(CultureInfo.InvariantCulture),
            uint ui => "n:" + ui.ToString(CultureInfo.InvariantCulture),
            decimal dec => "n:" + (dec / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture),
            double d => "n:" + d.ToString("R", CultureInfo.InvariantCulture),
            float f => "n:" + f.ToString("R", CultureInfo.InvariantCulture),
            IDictionary or IEnumerable => "j:" + (JsonNodeClrConverter.FromClr(item)?.ToJsonString() ?? string.Empty),
            _ => "o:" + Convert.ToString(item, CultureInfo.InvariantCulture)
        };
    }
}

public sealed class MatchesFunction : IBuiltInRuleFunction
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
    private const int MaxCachedRegexPatterns = 512;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Regex> PatternCache = new(StringComparer.Ordinal);

    public RuleFunctionDescriptor Descriptor { get; } = new(
        "matches", StdCoreFunctions.Category, 2, 2, ["value", "pattern"],
        "True if value is a string matching the regular expression pattern.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        if (args.Count < 2 || args[0] is not string text || args[1] is not string pattern)
        {
            return false;
        }

        try
        {
            var regex = GetOrCreateRegex(pattern);
            return regex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static Regex GetOrCreateRegex(string pattern)
    {
        if (PatternCache.TryGetValue(pattern, out var cached))
        {
            return cached;
        }

        var created = new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled, RegexTimeout);
        if (PatternCache.Count < MaxCachedRegexPatterns)
        {
            PatternCache.TryAdd(pattern, created);
        }

        return created;
    }
}

public sealed class SubmissionDateFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "submissionDate", StdCoreFunctions.Category, 0, 0, [],
        "Effective submission date as an ISO 8601 yyyy-MM-dd string.");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context) =>
        StdCoreFunctions.ResolveSubmissionDate(context);
}

public sealed class YearsAgoFunction : IBuiltInRuleFunction
{
    public RuleFunctionDescriptor Descriptor { get; } = new(
        "yearsAgo", StdCoreFunctions.Category, 1, 1, ["years"],
        "ISO 8601 yyyy-MM-dd date that is n years before submissionDate().");

    public object Invoke(IReadOnlyList<object?> args, RuleFunctionExecutionContext? context)
    {
        var baseDateStr = StdCoreFunctions.ResolveSubmissionDate(context);
        if (!DateOnly.TryParseExact(baseDateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var baseDate))
        {
            baseDate = DateOnly.FromDateTime(DateTime.UtcNow);
        }

        var years = args.Count > 0
            ? args[0] switch
            {
                long l => (int)l,
                int i => i,
                double d when double.IsFinite(d) => (int)Math.Truncate(d),
                decimal dec => (int)decimal.Truncate(dec),
                string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => 0
            }
            : 0;

        var minYearsOffset = 1 - baseDate.Year;
        var maxYearsOffset = 9999 - baseDate.Year;
        var clampedDelta = Math.Clamp(-years, minYearsOffset, maxYearsOffset);
        return baseDate.AddYears(clampedDelta).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
