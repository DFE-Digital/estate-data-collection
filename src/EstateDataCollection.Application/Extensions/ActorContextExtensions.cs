using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Common.Security;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.Extensions;

/// <summary>
/// DTO projection helpers for converting <see cref="IActorContext"/> into safe, non-secret
/// endpoint payloads and UI view models.
/// </summary>
public static class ActorContextExtensions
{
    public const string AnonymousOrganisationKey = "anonymous";

    /// <summary>
    /// Resolves the canonical owner organisation key from the authenticated caller's <see cref="IActorContext"/>,
    /// prioritising <see cref="IActorContext.ActorEnvelope"/> / <see cref="IActorContext.OrganisationKey"/>,
    /// explicit organisation metadata claims, and falling back to <see cref="IActorContext.ActorId"/>,
    /// <see cref="IActorContext.SubscriptionId"/>, or <see cref="AnonymousOrganisationKey"/> when unauthenticated.
    /// </summary>
    public static string GetOwnerOrganisationKey(this IActorContext? actor)
    {
        if (actor is null)
        {
            return AnonymousOrganisationKey;
        }

        if (!string.IsNullOrWhiteSpace(actor.ActorEnvelope?.OrgKey))
        {
            return actor.ActorEnvelope.OrgKey.Trim();
        }

        if (!string.IsNullOrWhiteSpace(actor.OrganisationKey))
        {
            return actor.OrganisationKey.Trim();
        }

        if (actor.Metadata is not null)
        {
            if (actor.Metadata.TryGetValue("organisationId", out var orgId) &&
                !string.IsNullOrWhiteSpace(orgId))
            {
                return orgId.Trim();
            }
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
        var actorTypeName = actor.ActorType != ActorType.Unknown
            ? actor.ActorType.ToString()
            : null;

        return new ActorContextDto(
            ActorId: actor.ActorId,
            ActorName: actor.ActorName,
            AuthenticationType: actor.AuthenticationType,
            AuthMechanic: string.IsNullOrWhiteSpace(authMechanic) ? null : authMechanic,
            SubscriptionId: actor.SubscriptionId,
            SubscriptionName: actor.SubscriptionName,
            Roles: actor.Roles.Count > 0 ? actor.Roles : null,
            Scopes: actor.Scopes.Count > 0 ? actor.Scopes : null,
            OrganisationKey: actor.ActorEnvelope?.OrgKey ?? actor.OrganisationKey,
            OrganisationName: actor.ActorEnvelope?.DisplayName,
            ActorType: actorTypeName,
            ActorPolicy: actor.ActorPolicy?.PolicyName,
            AuthProvider: string.IsNullOrWhiteSpace(actor.AuthProvider) ? null : actor.AuthProvider);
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
