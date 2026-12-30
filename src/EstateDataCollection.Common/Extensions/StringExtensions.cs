using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;

namespace EstateDataCollection.Common.Extensions;

public static partial class StringExtensions
{
    private static readonly ConcurrentDictionary<Type, IReadOnlyDictionary<string, PropertyInfo>> PropertyMapCache = new();

    public static string FormatWith(this string template, object values)
    {
        if (string.IsNullOrEmpty(template))
        {
            return template ?? string.Empty;
        }

        // If it's already a dictionary (e.g. from ErrorCodeExtensions)
        if (values is IDictionary dict)
        {
            return FormatWithNodeWrapperRegex().Replace(template, m =>
            {
                var key = m.Groups[1].Value;
                foreach (DictionaryEntry entry in dict)
                {
                    if (string.Equals(entry.Key.ToString(), key, StringComparison.OrdinalIgnoreCase))
                    {
                        return entry.Value?.ToString() ?? string.Empty;
                    }
                }
                return m.Value;
            });
        }

        // Cache reflected properties per POCO/anonymous type for O(1) case-insensitive lookup.
        var propertyMap = PropertyMapCache.GetOrAdd(values.GetType(), static type =>
        {
            var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            var map = new Dictionary<string, PropertyInfo>(props.Length, StringComparer.OrdinalIgnoreCase);
            foreach (var p in props)
            {
                map.TryAdd(p.Name, p);
            }

            return map;
        });

        return FormatWithNodeWrapperRegex().Replace(template, m =>
        {
            var key = m.Groups[1].Value;
            return propertyMap.TryGetValue(key, out var prop)
                ? prop.GetValue(values)?.ToString() ?? m.Value
                : m.Value;
        });
    }

    [GeneratedRegex(@"\{\*?(\w+)(?::[^}]+)?\}")]
    private static partial Regex FormatWithNodeWrapperRegex();
}
