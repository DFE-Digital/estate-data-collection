using System.Collections.ObjectModel;

namespace EstateDataCollection.Application.Abstraction.Dialects;

/// <summary>
/// Strongly-typed, dialect-namespaced key for opaque attachments stored in a <see cref="DialectAttachmentBag"/>.
/// Prevents string-key collisions across independent dialect plugins and carries owning <see cref="DialectId"/> metadata.
/// </summary>
public sealed record DialectAttachmentKey<T> where T : class
{
    public string DialectId { get; }
    public string Name { get; }
    public string FullKey { get; }

    private DialectAttachmentKey(string dialectId, string name)
    {
        if (string.IsNullOrWhiteSpace(dialectId))
        {
            throw new ArgumentException("Dialect ID cannot be null or whitespace.", nameof(dialectId));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Attachment name cannot be null or whitespace.", nameof(name));
        }

        DialectId = dialectId.Trim();
        Name = name.Trim();
        FullKey = $"{DialectId}:{Name}";
    }

    public static DialectAttachmentKey<T> Create(string dialectId, string name) => new(dialectId, name);

    public override string ToString() => FullKey;
}

/// <summary>
/// Immutable, strongly-typed container for opaque dialect-specific attachments carried across
/// schema parsing, verification, consistency analysis, and runtime rule evaluation.
/// Mirrors typed <c>IWorkflowContextItem</c> bags (ADR 0028/0031) so core layers remain 100% agnostic
/// of concrete dialect domain types.
/// </summary>
public sealed class DialectAttachmentBag
{
    private readonly IReadOnlyDictionary<string, Entry> _entries;
    private readonly IReadOnlySet<string> _dialectIds;

    public static DialectAttachmentBag Empty { get; } = new(
        new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase),
        primaryDialectId: null);

    private DialectAttachmentBag(
        Dictionary<string, Entry> entries,
        string? primaryDialectId)
    {
        _entries = new ReadOnlyDictionary<string, Entry>(entries);

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(primaryDialectId))
        {
            ids.Add(primaryDialectId.Trim());
        }

        foreach (var entry in entries.Values)
        {
            if (!string.IsNullOrWhiteSpace(entry.DialectId))
            {
                ids.Add(entry.DialectId);
            }
        }

        _dialectIds = ids;
        PrimaryDialectId = !string.IsNullOrWhiteSpace(primaryDialectId)
            ? primaryDialectId.Trim()
            : ids.Count == 1
                ? ids.First()
                : entries.Values.Select(e => e.DialectId).FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));
    }

    /// <summary>
    /// Owning dialect identifier when known (used for O(1) dialect resolution before predicate matching).
    /// </summary>
    public string? PrimaryDialectId { get; }

    public int Count => _entries.Count;

    public bool IsEmpty => _entries.Count == 0;

    public IReadOnlySet<string> DialectIds => _dialectIds;

    public bool ContainsDialect(string? dialectId) =>
        !string.IsNullOrWhiteSpace(dialectId) && _dialectIds.Contains(dialectId.Trim());

    public bool Contains<T>(DialectAttachmentKey<T> key) where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        return _entries.TryGetValue(key.FullKey, out var entry) && entry.Value is T;
    }

    public bool TryGet<T>(DialectAttachmentKey<T> key, out T? value) where T : class
    {
        ArgumentNullException.ThrowIfNull(key);

        if (_entries.TryGetValue(key.FullKey, out var entry) && entry.Value is T typed)
        {
            value = typed;
            return true;
        }

        value = null;
        return false;
    }

    public T? Get<T>(DialectAttachmentKey<T> key) where T : class =>
        TryGet(key, out var value) ? value : null;

    public T GetRequired<T>(DialectAttachmentKey<T> key) where T : class
    {
        if (TryGet(key, out var value) && value is not null)
        {
            return value;
        }

        throw new InvalidOperationException($"Dialect attachment '{key.FullKey}' was not present.");
    }

    public DialectAttachmentBag With<T>(DialectAttachmentKey<T> key, T value) where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

        var copy = CloneEntries(_entries);
        copy[key.FullKey] = new Entry(key.DialectId, value);
        return new DialectAttachmentBag(copy, PrimaryDialectId ?? key.DialectId);
    }

    public DialectAttachmentBag MergeWith(DialectAttachmentBag? secondary)
    {
        if (secondary is null || secondary.IsEmpty)
        {
            return this;
        }

        if (IsEmpty)
        {
            return secondary;
        }

        var merged = CloneEntries(_entries);
        foreach (var (k, v) in secondary._entries)
        {
            merged[k] = v;
        }

        return new DialectAttachmentBag(merged, PrimaryDialectId ?? secondary.PrimaryDialectId);
    }

    public static DialectAttachmentBag? Merge(
        DialectAttachmentBag? primary,
        DialectAttachmentBag? secondary)
    {
        if (primary is null || primary.IsEmpty)
        {
            return secondary is { IsEmpty: false } ? secondary : null;
        }

        if (secondary is null || secondary.IsEmpty)
        {
            return primary;
        }

        return primary.MergeWith(secondary);
    }

    public static DialectAttachmentBag Create<T>(DialectAttachmentKey<T> key, T value) where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

        return new DialectAttachmentBag(
            new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase)
            {
                [key.FullKey] = new Entry(key.DialectId, value)
            },
            key.DialectId);
    }

    public static DialectAttachmentBagBuilder CreateBuilder(string? primaryDialectId = null) =>
        new(primaryDialectId);

    private static Dictionary<string, Entry> CloneEntries(IReadOnlyDictionary<string, Entry> source)
    {
        var copy = new Dictionary<string, Entry>(source.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in source)
        {
            copy[k] = v;
        }

        return copy;
    }

    private readonly record struct Entry(string DialectId, object Value);

    public sealed class DialectAttachmentBagBuilder(string? primaryDialectId = null)
    {
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private string? _primaryDialectId = primaryDialectId;

        public DialectAttachmentBagBuilder Set<T>(DialectAttachmentKey<T> key, T value) where T : class
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(value);

            _entries[key.FullKey] = new Entry(key.DialectId, value);
            _primaryDialectId ??= key.DialectId;
            return this;
        }

        public DialectAttachmentBagBuilder MergeFrom(DialectAttachmentBag? bag)
        {
            if (bag is null || bag.IsEmpty)
            {
                return this;
            }

            foreach (var (k, v) in bag._entries)
            {
                _entries[k] = v;
            }

            _primaryDialectId ??= bag.PrimaryDialectId;
            return this;
        }

        public DialectAttachmentBag Build() =>
            _entries.Count == 0
                ? Empty
                : new DialectAttachmentBag(CloneEntries(_entries), _primaryDialectId);
    }
}

/// <summary>
/// Null-safe convenience extensions for inspecting <see cref="DialectAttachmentBag"/> instances.
/// </summary>
public static class DialectAttachmentBagExtensions
{
    public static bool HasAttachments(this DialectAttachmentBag? bag) =>
        bag is { IsEmpty: false };
}
