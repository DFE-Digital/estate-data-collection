using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Infrastructure.Persistence.IdentifierIndexing;

/// <summary>
/// Pure Null Object implementation of <see cref="IIdentifierIndexRepository"/> returning empty results
/// and no-op writes so callers never require nullable repository checks (ADR 0030).
/// </summary>
public sealed class NullIdentifierIndexRepository : IIdentifierIndexRepository
{
    private static readonly IReadOnlyList<IdentifierIndexEntry> EmptyEntries = [];

    public static NullIdentifierIndexRepository Instance { get; } = new();

    public Task<Result> UpsertEntryAsync(
        string identifierType,
        string identifierValue,
        IdentifierIndexEntry entry,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Result.Success());
    }

    public Task<Result<IReadOnlyList<IdentifierIndexEntry>>> GetEntriesAsync(
        string identifierType,
        string identifierValue,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Result<IReadOnlyList<IdentifierIndexEntry>>.Success(EmptyEntries));
    }

    public Task<Result<string?>> ReadSiblingPayloadAsync(
        IdentifierIndexEntry entry,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Result<string?>.Success(null));
    }
}
