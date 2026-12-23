using EstateDataCollection.AzureFunctions.Public.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace EstateDataCollection.AzureFunctions.Public.Security.Identity;

/// <summary>
/// Normalised identity extract produced by a single <see cref="IActorIdentityProvider"/>
/// (e.g. OAuth 2.0 Bearer JWT, FaUAPI Subscription Key, or a future external identity provider).
/// </summary>
public sealed record ActorIdentityMatch(
    string ProviderName,
    string AuthMechanic,
    string AuthenticationType,
    string? ActorId,
    string? ActorName = null,
    string? SubscriptionId = null,
    string? SubscriptionName = null,
    string? OrganisationId = null,
    string? ActorTypeHint = null,
    IReadOnlyList<string>? Roles = null,
    IReadOnlyList<string>? Scopes = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <summary>
/// Pluggable authentication identity provider resolving caller identity signals from an incoming
/// <see cref="HttpContext"/> into a normalised <see cref="ActorIdentityMatch"/>.
/// Priority-ordered and composed by <see cref="CompositeActorIdentityResolver"/> so new authentication
/// provider types can be added without modifying middleware, policies, or use cases.
/// </summary>
public interface IActorIdentityProvider
{
    int Priority { get; }

    string ProviderName { get; }

    bool IsEnabledForMode(PublicAuthMode mode);

    ActorIdentityMatch? TryResolve(
        HttpContext httpContext,
        PublicAuthOptions options,
        IHostEnvironment? hostEnvironment = null);
}
