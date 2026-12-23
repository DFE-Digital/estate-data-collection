using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Abstraction.Files;

/// <summary>
/// Core Storage abstraction for append-only organisation security flags and ETag-retried summary rollups
/// stored under <c>organisations/security-flags/{orgKey}/</c> (ADR 0023, ADR 0033).
/// </summary>
public interface IOrganisationSecurityFlagStore : IInfrastructure
{
    Task<Result<string>> AppendFlagAsync(
        OrganisationSecurityFlag flag,
        CancellationToken cancellationToken = default);

    Task<Result<OrganisationSecurityFlagSummary?>> GetSummaryAsync(
        string orgKey,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<OrganisationSecurityFlagSummary>>> ListSummariesAsync(
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<OrganisationSecurityFlag>>> ListFlagsAsync(
        string orgKey,
        CancellationToken cancellationToken = default);
}
