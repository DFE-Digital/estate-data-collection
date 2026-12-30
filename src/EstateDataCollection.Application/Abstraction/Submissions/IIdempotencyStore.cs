using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Submissions;

/// <summary>
/// Persisted response snapshot for HTTP <c>Idempotency-Key</c> replay protection on resource-creating POST operations.
/// </summary>
public sealed record IdempotencyRecord(
    string Scope,
    string KeyHash,
    string RequestFingerprint,
    string ResponseJson,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Stores and retrieves idempotent command responses scoped by operation, tenant/organisation, and client-supplied
/// <c>Idempotency-Key</c> header so network retries never create duplicate submissions or orphaned file uploads (ADR 0036).
/// </summary>
public interface IIdempotencyStore : IInfrastructure
{
    Task<Result<IdempotencyRecord?>> TryGetAsync(
        string scope,
        string ownerScopeKey,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<Result> SaveAsync(
        string scope,
        string ownerScopeKey,
        string idempotencyKey,
        string requestFingerprint,
        string responseJson,
        TimeSpan ttl,
        CancellationToken cancellationToken = default);
}

public sealed class NullIdempotencyStore : IIdempotencyStore
{
    public static NullIdempotencyStore Instance { get; } = new();

    public Task<Result<IdempotencyRecord?>> TryGetAsync(
        string scope,
        string ownerScopeKey,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Result<IdempotencyRecord?>.Success(null));

    public Task<Result> SaveAsync(
        string scope,
        string ownerScopeKey,
        string idempotencyKey,
        string requestFingerprint,
        string responseJson,
        TimeSpan ttl,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Result.Success());
}
