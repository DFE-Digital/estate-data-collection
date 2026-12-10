using System.Text.Json;
using System.Text.Json.Serialization;

namespace EstateDataCollection.Common.Converters;

/// <summary>
/// String-first enum JSON converter that accepts both string names (case-insensitive) and integer values,
/// falling back to <c>default(TEnum)</c> when encountering legacy empty, null, or unrecognised values
/// in pre-existing persisted documents.
/// </summary>
public sealed class FallbackStringEnumJsonConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return default;
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            var raw = reader.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return default;
            }

            return Enum.TryParse<TEnum>(raw.Trim(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : default;
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var numeric))
        {
            var candidate = (TEnum)Enum.ToObject(typeof(TEnum), numeric);
            return Enum.IsDefined(candidate) ? candidate : default;
        }

        return default;
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(Enum.GetName(value) ?? value.ToString());
    }
}
