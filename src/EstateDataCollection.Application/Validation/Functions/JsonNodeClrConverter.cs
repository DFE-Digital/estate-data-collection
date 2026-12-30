using System.Text.Json;
using System.Text.Json.Nodes;

namespace EstateDataCollection.Application.Validation.Functions;

/// <summary>
/// Converts <see cref="JsonNode"/> trees to plain CLR values (<c>bool</c>, <c>long</c>, <c>double</c>,
/// <c>string</c>, <c>List&lt;object?&gt;</c>, <c>Dictionary&lt;string, object?&gt;</c>, <c>null</c>)
/// suitable for both CEL (<c>NativeTypeAdapter</c>) and engine-agnostic <see cref="IBuiltInRuleFunction"/> calls.
/// </summary>
public static class JsonNodeClrConverter
{
    public static object? ToClr(JsonNode? node, Func<string, string>? keyMapper = null)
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
                list.Add(ToClr(item, keyMapper));
            }

            return list;
        }

        if (node is JsonObject obj)
        {
            var map = new Dictionary<string, object?>(obj.Count, StringComparer.Ordinal);
            foreach (var (k, v) in obj)
            {
                var mappedKey = keyMapper is not null ? keyMapper(k) : k;
                map[mappedKey] = ToClr(v, keyMapper);
            }

            return map;
        }

        return null;
    }

    public static JsonNode? FromClr(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case JsonNode node:
                return node.DeepClone();
            case bool b:
                return JsonValue.Create(b);
            case int i:
                return JsonValue.Create(i);
            case long l:
                return JsonValue.Create(l);
            case uint ui:
                return JsonValue.Create(ui);
            case ulong ul:
                return JsonValue.Create(ul);
            case short sh:
                return JsonValue.Create(sh);
            case ushort ush:
                return JsonValue.Create(ush);
            case byte by:
                return JsonValue.Create(by);
            case sbyte sby:
                return JsonValue.Create(sby);
            case float f:
                return JsonValue.Create(f);
            case double d:
                return JsonValue.Create(d);
            case decimal dec:
                return JsonValue.Create(dec);
            case string s:
                return JsonValue.Create(s);
            case IEnumerable<KeyValuePair<string, object?>> dict:
            {
                var obj = new JsonObject();
                foreach (var (k, v) in dict)
                {
                    obj[k] = FromClr(v);
                }

                return obj;
            }
            case System.Collections.IDictionary nonGenDict:
            {
                var obj = new JsonObject();
                foreach (System.Collections.DictionaryEntry entry in nonGenDict)
                {
                    var key = entry.Key?.ToString();
                    if (key is not null)
                    {
                        obj[key] = FromClr(entry.Value);
                    }
                }

                return obj;
            }
            case System.Collections.IEnumerable seq:
            {
                var arr = new JsonArray();
                foreach (var item in seq)
                {
                    arr.Add(FromClr(item));
                }

                return arr;
            }
            default:
                return JsonValue.Create(value.ToString());
        }
    }
}
