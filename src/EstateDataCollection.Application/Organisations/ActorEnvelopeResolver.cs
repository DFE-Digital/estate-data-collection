using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.Organisations;

/// <summary>
/// Resolves a canonical <see cref="ActorEnvelope"/> from persisted <see cref="OrganisationEnvelope"/> records,
/// configured actor-to-organisation maps, DSI / OAuth organisation claims, or fallback caller identity.
/// Fails closed (propagates storage failure) if <see cref="IOrganisationEnvelopeStore"/> encounters an I/O error.
/// </summary>
public sealed class ActorEnvelopeResolver(
    IOrganisationEnvelopeStore envelopeStore
) : IActorEnvelopeResolver
{
    public async Task<Result<ActorEnvelope>> ResolveAsync(
        IActorContext actor,
        IReadOnlyDictionary<string, string>? configuredActorOrgMap = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (!actor.IsAuthenticated)
        {
            return Result<ActorEnvelope>.Failure(Error.Unauthorised(0, string.Empty));
        }

        var candidates = CollectCandidateIdentifiers(actor);

        // 1. Persisted OrganisationEnvelope lookup (matches OrgKey, DsiOrganisationId, or any BoundActorId)
        if (candidates.Count > 0)
        {
            var storeResult = await envelopeStore.FindByActorIdAsync(candidates, cancellationToken);
            if (storeResult.IsFailure)
            {
                return storeResult.Error;
            }

            if (storeResult.Value is { Envelope: { } matchedEnvelope })
            {
                return ActorEnvelope.FromOrganisationEnvelope(matchedEnvelope, "EnvelopeStore");
            }
        }

        // 2. Configured ActorOrganisationMap lookup (allows config-driven canonical org consolidation)
        var mappedOrgKey = LookupMappedOrgKey(configuredActorOrgMap, candidates);
        if (!string.IsNullOrWhiteSpace(mappedOrgKey))
        {
            var normalisedMapped = OrganisationEnvelope.NormaliseOrgKey(mappedOrgKey);
            if (!string.IsNullOrWhiteSpace(normalisedMapped))
            {
                var mappedLookup = await envelopeStore.GetAsync(normalisedMapped, cancellationToken);
                if (mappedLookup.IsFailure)
                {
                    return mappedLookup.Error;
                }

                if (mappedLookup.Value is { Envelope: { } mappedEnvelope })
                {
                    return ActorEnvelope.FromOrganisationEnvelope(mappedEnvelope, "EnvelopeStore");
                }

                return new ActorEnvelope(
                    OrgKey: normalisedMapped,
                    DisplayName: actor.ActorName ?? actor.SubscriptionName,
                    Status: OrganisationStatus.Active,
                    IsRegisteredEnvelope: true,
                    ResolutionSource: "ConfigMap");
            }
        }

        // 3. Explicit DSI or OAuth/Gateway organisation claim
        var explicitOrgId = TryGetMetadata(actor, "organisationId");
        if (!string.IsNullOrWhiteSpace(explicitOrgId))
        {
            var normalisedClaim = OrganisationEnvelope.NormaliseOrgKey(explicitOrgId);
            if (!string.IsNullOrWhiteSpace(normalisedClaim))
            {
                return new ActorEnvelope(
                    OrgKey: normalisedClaim,
                    DisplayName: actor.ActorName ?? actor.SubscriptionName,
                    Status: OrganisationStatus.Active,
                    IsRegisteredEnvelope: false,
                    ResolutionSource: "OrganisationClaim");
            }
        }

        // 4. Backwards-compatible fallback to ActorId / SubscriptionId
        var fallbackKey = actor.GetOwnerOrganisationKey();
        return new ActorEnvelope(
            OrgKey: fallbackKey,
            DisplayName: actor.ActorName ?? actor.SubscriptionName,
            Status: OrganisationStatus.Active,
            IsRegisteredEnvelope: false,
            ResolutionSource: "ActorIdFallback");
    }

    private static List<string> CollectCandidateIdentifiers(IActorContext actor)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>(6);

        void AddIfPresent(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                var trimmed = value.Trim();
                if (seen.Add(trimmed))
                {
                    list.Add(trimmed);
                }
            }
        }

        AddIfPresent(TryGetMetadata(actor, "dsiOrganisationId"));
        AddIfPresent(TryGetMetadata(actor, "organisationId"));
        AddIfPresent(actor.ActorId);
        AddIfPresent(actor.SubscriptionId);
        AddIfPresent(TryGetMetadata(actor, "oauthClientId"));
        AddIfPresent(TryGetMetadata(actor, "keyFingerprint"));

        return list;
    }

    private static string? LookupMappedOrgKey(
        IReadOnlyDictionary<string, string>? map,
        IReadOnlyList<string> candidates)
    {
        if (map is null || map.Count == 0)
        {
            return null;
        }

        foreach (var candidate in candidates)
        {
            if (map.TryGetValue(candidate, out var mapped) && !string.IsNullOrWhiteSpace(mapped))
            {
                return mapped.Trim();
            }
        }

        return null;
    }

    private static string? TryGetMetadata(IActorContext actor, string key)
    {
        return actor.Metadata is not null &&
               actor.Metadata.TryGetValue(key, out var val) &&
               !string.IsNullOrWhiteSpace(val)
            ? val.Trim()
            : null;
    }
}
