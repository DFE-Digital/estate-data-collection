using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace EstateDataCollection.Infrastructure.Registry;

/// <summary>
/// Hardened YAML parsing wrapper that blocks YAML alias-expansion ("Billion Laughs") attacks,
/// caps parser event count and nesting depth, and bounds serialised JSON output size.
/// </summary>
internal static class BoundedYamlParser
{
    public const int DefaultMaxDepth = 64;
    public const int DefaultMaxEvents = 500_000;
    public const int DefaultMaxJsonBytes = 32 * 1024 * 1024;

    public static object? Deserialize(
        string yaml,
        IDeserializer deserializer,
        int maxDepth = DefaultMaxDepth,
        int maxEvents = DefaultMaxEvents)
    {
        using var reader = new StringReader(yaml);
        var innerParser = new Parser(reader);
        var boundedParser = new GuardedYamlParser(innerParser, maxDepth, maxEvents);
        return deserializer.Deserialize(boundedParser);
    }

    public static string? DeserializeToJsonString(
        string yaml,
        IDeserializer deserializer,
        ISerializer jsonSerializer,
        int maxDepth = DefaultMaxDepth,
        int maxEvents = DefaultMaxEvents,
        int maxJsonChars = DefaultMaxJsonBytes)
    {
        var yamlObject = Deserialize(yaml, deserializer, maxDepth, maxEvents);
        if (yamlObject is null)
        {
            return null;
        }

        using var writer = new BoundedStringWriter(maxJsonChars);
        jsonSerializer.Serialize(writer, yamlObject);
        return writer.ToString();
    }

    private sealed class GuardedYamlParser(IParser inner, int maxDepth, int maxEvents) : IParser
    {
        private int _eventCount;
        private int _depth;

        public ParsingEvent? Current => inner.Current;

        public bool MoveNext()
        {
            if (!inner.MoveNext())
            {
                return false;
            }

            if (++_eventCount > maxEvents)
            {
                throw new YamlException($"YAML document exceeds maximum permitted node/event count ({maxEvents:N0}).");
            }

            var current = inner.Current;
            switch (current)
            {
                case AnchorAlias:
                    throw new YamlException("YAML aliases (*alias) are forbidden to prevent alias-expansion (Billion Laughs) attacks.");
                case MappingStart or SequenceStart:
                    if (++_depth > maxDepth)
                    {
                        throw new YamlException($"YAML nesting depth exceeds maximum permitted depth ({maxDepth}).");
                    }

                    break;
                case MappingEnd or SequenceEnd:
                    if (_depth > 0)
                    {
                        _depth--;
                    }

                    break;
            }

            return true;
        }
    }

    private sealed class BoundedStringWriter(int maxChars) : TextWriter
    {
        private readonly StringBuilder _sb = new();

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            EnsureCapacity(1);
            _sb.Append(value);
        }

        public override void Write(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            EnsureCapacity(value.Length);
            _sb.Append(value);
        }

        public override void Write(char[] buffer, int index, int count)
        {
            EnsureCapacity(count);
            _sb.Append(buffer, index, count);
        }

        private void EnsureCapacity(int additional)
        {
            if (_sb.Length + additional > maxChars)
            {
                throw new InvalidOperationException(
                    $"Serialised YAML document exceeds maximum permitted size ({maxChars:N0} characters).");
            }
        }

        public override string ToString() => _sb.ToString();
    }
}
