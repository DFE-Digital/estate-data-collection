using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.Organisations;

/// <summary>
/// Pure Null Object implementation of <see cref="IOrganisationEnvelopeStore"/> (ADR 0030)
/// for lightweight unit tests and environments without Core organisation storage configured.
/// </summary>
public sealed class NullOrganisationEnvelopeStore : IOrganisationEnvelopeStore
{
    public static readonly NullOrganisationEnvelopeStore Instance = new();

    private NullOrganisationEnvelopeStore()
    {
    }

    public Task<Result<OrganisationEnvelopeRecord?>> GetAsync(
        string orgKey,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<OrganisationEnvelopeRecord?>.Success(null));

    public Task<Result<OrganisationEnvelopeRecord?>> FindByActorIdAsync(
        IEnumerable<string> candidateActorIds,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<OrganisationEnvelopeRecord?>.Success(null));

    public Task<Result<OrganisationEnvelopeRecord>> SaveAsync(
        OrganisationEnvelope envelope,
        string? expectedETag = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<OrganisationEnvelopeRecord>.Failure(
            Error.Failure(
                ErrorCodes.StorageUploadFailed,
                new { Message = "Organisation envelope storage is not configured." })));

    public Task<Result<IReadOnlyList<OrganisationEnvelope>>> ListAsync(
        OrganisationStatus? status = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<IReadOnlyList<OrganisationEnvelope>>.Success(Array.Empty<OrganisationEnvelope>()));
}
