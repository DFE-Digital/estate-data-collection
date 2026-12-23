using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.Abstraction.Organisations;

/// <summary>
/// Persisted <see cref="OrganisationEnvelope"/> paired with its storage concurrency ETag.
/// </summary>
public sealed record OrganisationEnvelopeRecord(
    OrganisationEnvelope Envelope,
    string? ETag);

/// <summary>
/// Core Storage abstraction for permanent Surveyor / Consumer <see cref="OrganisationEnvelope"/> records
/// stored under <c>organisations/envelopes/{orgKey}.json</c>.
/// </summary>
public interface IOrganisationEnvelopeStore : IInfrastructure
{
    Task<Result<OrganisationEnvelopeRecord?>> GetAsync(
        string orgKey,
        CancellationToken cancellationToken = default);

    Task<Result<OrganisationEnvelopeRecord?>> FindByActorIdAsync(
        IEnumerable<string> candidateActorIds,
        CancellationToken cancellationToken = default);

    Task<Result<OrganisationEnvelopeRecord>> SaveAsync(
        OrganisationEnvelope envelope,
        string? expectedETag = null,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<OrganisationEnvelope>>> ListAsync(
        OrganisationStatus? status = null,
        CancellationToken cancellationToken = default);
}
