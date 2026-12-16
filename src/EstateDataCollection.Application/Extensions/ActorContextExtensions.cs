using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Common.Security;

namespace EstateDataCollection.Application.Extensions;

/// <summary>
/// DTO projection helpers for converting <see cref="IActorContext"/> into safe, non-secret
/// endpoint payloads and UI view models.
/// </summary>
public static class ActorContextExtensions
{
    public const string AnonymousOrganisationKey = "anonymous";

    /// <summary>
    /// Resolves the owner organisation key from the authenticated caller's <see cref="IActorContext"/>,
    /// using <see cref="IActorContext.ActorId"/> (falling back to <see cref="IActorContext.SubscriptionId"/>,
    /// or <see cref="AnonymousOrganisationKey"/> when unauthenticated).
    /// </summary>
    public static string GetOwnerOrganisationKey(this IActorContext? actor)
    {
        if (actor is null)
        {
            return AnonymousOrganisationKey;
        }

        if (!string.IsNullOrWhiteSpace(actor.ActorId))
        {
            return actor.ActorId.Trim();
        }

        if (!string.IsNullOrWhiteSpace(actor.SubscriptionId))
        {
            return actor.SubscriptionId.Trim();
        }

        return AnonymousOrganisationKey;
    }

    /// <summary>
    /// Projects an authenticated <see cref="IActorContext"/> to a non-secret <see cref="ActorContextDto"/>,
    /// returning <see langword="null"/> when the caller is anonymous or unauthenticated.
    /// </summary>
    public static ActorContextDto? ToDto(this IActorContext? actor)
    {
        if (actor is not { IsAuthenticated: true })
        {
            return null;
        }

        actor.Metadata.TryGetValue("authMechanic", out var authMechanic);

        return new ActorContextDto(
            ActorId: actor.ActorId,
            ActorName: actor.ActorName,
            AuthenticationType: actor.AuthenticationType,
            AuthMechanic: string.IsNullOrWhiteSpace(authMechanic) ? null : authMechanic,
            SubscriptionId: actor.SubscriptionId,
            SubscriptionName: actor.SubscriptionName,
            Roles: actor.Roles.Count > 0 ? actor.Roles : null,
            Scopes: actor.Scopes.Count > 0 ? actor.Scopes : null);
    }

    /// <summary>
    /// Projects an authenticated <see cref="IActorContext"/> to a custom DTO or view model using the supplied
    /// mapping function, returning <see langword="default"/> when unauthenticated.
    /// </summary>
    public static TDto? ToDto<TDto>(this IActorContext? actor, Func<ActorContextDto, TDto> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        var dto = actor.ToDto();
        return dto is null ? default : map(dto);
    }
}
