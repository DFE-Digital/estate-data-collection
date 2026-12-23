using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Files;

/// <summary>
/// Pure Null Object implementation of <see cref="IOrganisationSecurityFlagStore"/> (ADR 0030).
/// </summary>
public sealed class NullOrganisationSecurityFlagStore : IOrganisationSecurityFlagStore
{
    public static readonly NullOrganisationSecurityFlagStore Instance = new();

    private NullOrganisationSecurityFlagStore()
    { }

    public Task<Result<string>> AppendFlagAsync(
        OrganisationSecurityFlag flag,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<string>.Success(string.Empty));
    }

    public Task<Result<OrganisationSecurityFlagSummary?>> GetSummaryAsync(
        string orgKey,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<OrganisationSecurityFlagSummary?>.Success(null));
    }

    public Task<Result<IReadOnlyList<OrganisationSecurityFlagSummary>>> ListSummariesAsync(
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<IReadOnlyList<OrganisationSecurityFlagSummary>>.Success([]));
    }

    public Task<Result<IReadOnlyList<OrganisationSecurityFlag>>> ListFlagsAsync(
        string orgKey,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            Result<IReadOnlyList<OrganisationSecurityFlag>>.Success([]));
    }
}
