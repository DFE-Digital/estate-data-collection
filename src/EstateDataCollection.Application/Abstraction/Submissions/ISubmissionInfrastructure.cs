using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Abstraction.Submissions;

public interface ISubmissionInfrastructure : IInfrastructure
{
    Task<Result<Guid>> CreateSessionAsync(SubmissionSession session, CancellationToken cancellationToken = default);
    Task<Result<SubmissionSession>> GetSessionAsync(Guid submissionId, CancellationToken cancellationToken = default);
    Task<Result> SaveDraftPayloadAsync(Guid submissionId, string rawPayloadJson, CancellationToken cancellationToken = default);

    Task<Result> SaveDraftPayloadAsync(
        Guid submissionId,
        string rawPayloadJson,
        DraftMergeStrategy mergeStrategy,
        CancellationToken cancellationToken = default)
    {
        return SaveDraftPayloadAsync(submissionId, rawPayloadJson, cancellationToken);
    }

    Task<Result> SaveDraftPayloadAsync(
        Guid submissionId,
        string rawPayloadJson,
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules,
        CancellationToken cancellationToken = default)
    {
        return keyedArrayRules is { Count: > 0 }
            ? SaveDraftPayloadAsync(submissionId, rawPayloadJson, DraftMergeStrategy.KeyedArray, cancellationToken)
            : SaveDraftPayloadAsync(submissionId, rawPayloadJson, cancellationToken);
    }
    Task<Result<string>> GetDraftPayloadAsync(Guid submissionId, CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<SubmissionDraftItem>>> GetDraftItemsAsync(
        Guid submissionId,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Result<IReadOnlyList<SubmissionDraftItem>>.Success(Array.Empty<SubmissionDraftItem>()));
    }

    Task<Result<string>> PromoteToProcessedAsync(
        Guid submissionId,
        string? identifierType,
        string? identifierValue,
        string schemaName,
        int schemaVersion,
        CancellationToken cancellationToken = default);

    Task<Result<string>> PromoteToProcessedAsync(
        Guid submissionId,
        string? identifierType,
        string? identifierValue,
        string schemaName,
        int schemaVersion,
        bool updateIdentifierIndex,
        CancellationToken cancellationToken = default)
    {
        return PromoteToProcessedAsync(
            submissionId,
            identifierType,
            identifierValue,
            schemaName,
            schemaVersion,
            cancellationToken);
    }

    Task<Result<string>> PromoteToProcessedAsync(
        Guid submissionId,
        string? identifierType,
        string? identifierValue,
        string schemaName,
        int schemaVersion,
        bool updateIdentifierIndex,
        string? resolvedSemanticVersion,
        CancellationToken cancellationToken = default)
    {
        return updateIdentifierIndex
            ? PromoteToProcessedAsync(
                submissionId,
                identifierType,
                identifierValue,
                schemaName,
                schemaVersion,
                updateIdentifierIndex: true,
                cancellationToken)
            : PromoteToProcessedAsync(
                submissionId,
                identifierType,
                identifierValue,
                schemaName,
                schemaVersion,
                cancellationToken);
    }

    Task<Result<string>> PromoteToProcessedAsync(
        Guid submissionId,
        string? identifierType,
        string? identifierValue,
        string schemaName,
        int schemaVersion,
        bool updateIdentifierIndex,
        string? resolvedSemanticVersion,
        string? overridePayloadJson,
        CancellationToken cancellationToken = default)
    {
        return !string.IsNullOrWhiteSpace(resolvedSemanticVersion)
            ? PromoteToProcessedAsync(
                submissionId,
                identifierType,
                identifierValue,
                schemaName,
                schemaVersion,
                updateIdentifierIndex,
                resolvedSemanticVersion,
                cancellationToken)
            : updateIdentifierIndex
                ? PromoteToProcessedAsync(
                    submissionId,
                    identifierType,
                    identifierValue,
                    schemaName,
                    schemaVersion,
                    updateIdentifierIndex: true,
                    cancellationToken)
                : PromoteToProcessedAsync(
                    submissionId,
                    identifierType,
                    identifierValue,
                    schemaName,
                    schemaVersion,
                    cancellationToken);
    }
}
