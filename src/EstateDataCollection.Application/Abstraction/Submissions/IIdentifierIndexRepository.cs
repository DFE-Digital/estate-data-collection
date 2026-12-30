using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Abstraction.Submissions;

public interface IIdentifierIndexRepository : IInfrastructure
{
    Task<Result> UpsertEntryAsync(
        string identifierType,
        string identifierValue,
        IdentifierIndexEntry entry,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<IdentifierIndexEntry>>> GetEntriesAsync(
        string identifierType,
        string identifierValue,
        CancellationToken cancellationToken = default);

    Task<Result<string?>> ReadSiblingPayloadAsync(
        IdentifierIndexEntry entry,
        CancellationToken cancellationToken = default);

    Task<Result<string?>> ReadSiblingPayloadAsync(
        IdentifierIndexEntry entry,
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules,
        CancellationToken cancellationToken = default)
    {
        return ReadSiblingPayloadAsync(entry, cancellationToken);
    }
}
