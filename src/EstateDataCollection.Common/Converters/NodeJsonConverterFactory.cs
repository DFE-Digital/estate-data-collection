using System.Text.Json;
using System.Text.Json.Serialization;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Common.Converters;

/// <summary>
/// JSON converter factory for <see cref="Node{T}"/> that serialises nodes as <c>{ "key": ..., "name": "..." }</c>
/// while supporting backwards-compatible deserialisation from legacy plain strings (e.g. <c>"Succeeded"</c>),
/// raw numbers (e.g. <c>0</c>), or object representations with either numeric or string <c>key</c> values.
/// </summary>
public sealed class NodeJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType &&
        typeToConvert.GetGenericTypeDefinition() == typeof(Node<>);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var keyType = typeToConvert.GetGenericArguments()[0];
        var converterType = typeof(NodeJsonConverter<>).MakeGenericType(keyType);
        return (JsonConverter)Activator.CreateInstance(converterType)!;
    }

    private sealed class NodeJsonConverter<T> : JsonConverter<Node<T>> where T : struct
    {
        private static readonly bool IsEnumType = typeof(T).IsEnum;
        private static readonly bool IsUnsignedLongEnum = IsEnumType && Enum.GetUnderlyingType(typeof(T)) == typeof(ulong);

        public override Node<T>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return reader.TokenType switch
            {
                JsonTokenType.Null => null,
                JsonTokenType.String => ReadFromString(reader.GetString()),
                JsonTokenType.Number => ReadFromNumber(ref reader, options),
                JsonTokenType.StartObject => ReadFromObject(ref reader, options),
                _ => throw new JsonException(
                    $"Unexpected JSON token '{reader.TokenType}' when deserialising Node<{typeof(T).Name}>.")
            };
        }

        public override void Write(Utf8JsonWriter writer, Node<T> value, JsonSerializerOptions options)
        {
            var keyPropName = options.PropertyNamingPolicy?.ConvertName(nameof(Node<T>.Key)) ?? nameof(Node<T>.Key);
            var namePropName = options.PropertyNamingPolicy?.ConvertName(nameof(Node<T>.Name)) ?? nameof(Node<T>.Name);

            writer.WriteStartObject();
            writer.WritePropertyName(keyPropName);

            if (IsEnumType)
            {
                if (IsUnsignedLongEnum)
                {
                    writer.WriteNumberValue(Convert.ToUInt64(value.Key));
                }
                else
                {
                    writer.WriteNumberValue(Convert.ToInt64(value.Key));
                }
            }
            else
            {
                JsonSerializer.Serialize(writer, value.Key, options);
            }

            writer.WriteString(namePropName, value.Name);
            writer.WriteEndObject();
        }

        private static Node<T> ReadFromString(string? raw)
        {
            if (IsEnumType && TryParseEnum(raw, out var enumKey))
            {
                return new Node<T>(enumKey, ResolveDisplayName(enumKey, null));
            }

            throw new JsonException(
                $"The JSON string value '{raw}' could not be converted to Node<{typeof(T).Name}>.");
        }

        private static Node<T> ReadFromNumber(ref Utf8JsonReader reader, JsonSerializerOptions options)
        {
            if (IsEnumType)
            {
                var enumKey = ReadEnumFromNumber(ref reader);
                return new Node<T>(enumKey, ResolveDisplayName(enumKey, null));
            }

            var key = JsonSerializer.Deserialize<T>(ref reader, options);
            return new Node<T>(key, key.ToString() ?? string.Empty);
        }

        private static Node<T> ReadFromObject(ref Utf8JsonReader reader, JsonSerializerOptions options)
        {
            var hasKey = false;
            T key = default;
            string? name = null;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    if (!hasKey && IsEnumType && !string.IsNullOrWhiteSpace(name) && TryParseEnum(name, out var keyFromName))
                    {
                        key = keyFromName;
                        hasKey = true;
                    }

                    if (!hasKey)
                    {
                        throw new JsonException(
                            $"Missing or invalid 'Key' property when deserialising Node<{typeof(T).Name}>.");
                    }

                    return new Node<T>(key, ResolveDisplayName(key, name));
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    throw new JsonException(
                        $"Expected property name when deserialising Node<{typeof(T).Name}>, got '{reader.TokenType}'.");
                }

                var propertyName = reader.GetString();
                if (!reader.Read())
                {
                    throw new JsonException($"Unexpected end of JSON when deserialising Node<{typeof(T).Name}>.");
                }

                if (string.Equals(propertyName, nameof(Node<T>.Key), StringComparison.OrdinalIgnoreCase))
                {
                    if (reader.TokenType == JsonTokenType.Null)
                    {
                        continue;
                    }

                    if (IsEnumType)
                    {
                        key = reader.TokenType switch
                        {
                            JsonTokenType.Number => ReadEnumFromNumber(ref reader),
                            JsonTokenType.String when TryParseEnum(reader.GetString(), out var parsed) => parsed,
                            _ => throw new JsonException(
                                $"Unable to convert 'Key' token '{reader.TokenType}' to enum {typeof(T).Name}.")
                        };
                        hasKey = true;
                    }
                    else
                    {
                        key = JsonSerializer.Deserialize<T>(ref reader, options);
                        hasKey = true;
                    }
                }
                else if (string.Equals(propertyName, nameof(Node<T>.Name), StringComparison.OrdinalIgnoreCase))
                {
                    name = reader.TokenType == JsonTokenType.Null ? null : reader.GetString();
                }
                else
                {
                    reader.Skip();
                }
            }

            throw new JsonException($"Unexpected end of JSON object when deserialising Node<{typeof(T).Name}>.");
        }

        private static T ReadEnumFromNumber(ref Utf8JsonReader reader)
        {
            object boxed = IsUnsignedLongEnum
                ? (reader.TryGetUInt64(out var ul)
                    ? Enum.ToObject(typeof(T), ul)
                    : throw new JsonException($"Unable to read numeric enum value for {typeof(T).Name}."))
                : (reader.TryGetInt64(out var l)
                    ? Enum.ToObject(typeof(T), l)
                    : throw new JsonException($"Unable to read numeric enum value for {typeof(T).Name}."));

            var typed = (T)boxed;
            if (!Enum.IsDefined(typeof(T), typed))
            {
                throw new JsonException($"Numeric value '{boxed}' is not a defined member of {typeof(T).Name}.");
            }

            return typed;
        }

        private static bool TryParseEnum(string? raw, out T value)
        {
            value = default;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            var trimmed = raw.Trim();

            if (typeof(T) == typeof(RuleSeverity) && RuleSeverityExtensions.TryParse(trimmed, out var severity))
            {
                value = (T)(object)severity;
                return true;
            }

            if (Enum.TryParse(typeof(T), trimmed, ignoreCase: true, out var parsed) &&
                parsed is T typed &&
                Enum.IsDefined(typeof(T), typed))
            {
                value = typed;
                return true;
            }

            return false;
        }

        private static string ResolveDisplayName(T key, string? explicitName)
        {
            if (!string.IsNullOrWhiteSpace(explicitName))
            {
                return explicitName;
            }

            return IsEnumType
                ? Enum.GetName(typeof(T), key) ?? key.ToString() ?? string.Empty
                : key.ToString() ?? string.Empty;
        }
    }
}
