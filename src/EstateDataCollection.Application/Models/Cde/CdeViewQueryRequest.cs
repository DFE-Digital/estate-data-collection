using EstateDataCollection.Application.Abstraction.Cde;

namespace EstateDataCollection.Application.Models.Cde;

/// <summary>
/// Resolved runtime query request passed to <see cref="ICdeViewProvider.QueryViewAsync"/>.
/// All filter expressions have already been resolved into concrete values by the caller.
/// </summary>
public sealed record CdeViewQueryRequest(
    string ViewAddress,
    IReadOnlyDictionary<string, string>? ResolvedFilters = null,
    IReadOnlyDictionary<string, string>? ColumnMapping = null,
    int? CacheSeconds = null,
    string? Connector = null);
