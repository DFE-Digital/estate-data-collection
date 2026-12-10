using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;

namespace EstateDataCollection.Common;

/// <summary>
/// Key/name pair representing an enumerated lookup or lifecycle state in API responses.
/// </summary>
/// <typeparam name="T">Underlying integral or enum key type.</typeparam>
/// <param name="Key">Identifier of the node.</param>
/// <param name="Name">Human-readable display name of the node.</param>
[JsonConverter(typeof(NodeJsonConverterFactory))]
public record Node<T>(T Key, string Name) where T : struct
{
    public override string ToString()
    {
        return Name;
    }

    public static implicit operator T(Node<T> node)
    {
        return node.Key;
    }

    public static implicit operator string(Node<T> node)
    {
        return node.Name;
    }

    public static implicit operator Node<T>(T key)
    {
        return typeof(T).IsEnum 
            ? new Node<T>(key, Enum.GetName(typeof(T), key) ?? string.Empty) 
            : new Node<T>(key, key.ToString() ?? string.Empty);
    }
};
