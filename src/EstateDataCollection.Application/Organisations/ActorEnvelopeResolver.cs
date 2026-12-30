using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Organisations;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Organisations;

namespace EstateDataCollection.Application.Organisations;

/// <summary>
/// Resolves a canonical <see cref="ActorEnvelope"/> (including <see cref="ActorType"/>) from persisted
/// <see cref="OrganisationEnvelope"/> records, configured actor-to-organisation and actor-type maps,
/// identity-provider organisation/actor-type claims, or fallback caller identity.
/// Fails closed (propagates storage failure) if <see cref="IOrganisationEnvelopeStore"/> encounters an I/O error.
/// </summary>
public sealed class ActorEnvelopeResolver(
    IOrganisationEnvelopeStore envelopeStore
) : IActorEnvelopeResolver
{
    public async Task<Result<ActorEnvelope>> ResolveAsync(
        IActorContext actor,
        IReadOnlyDictionary<string, string>? configuredActorOrgMap = null,
        IReadOnlyDictionary<string, string>? configuredActorTypeMap = null,
        ActorType defaultActorType = ActorType.Surveyor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (!actor.IsAuthenticated)
        {
            return Result<ActorEnvelope>.Failure(Error.Unauthorised(
                "Auth.Unauthorised",
                "An authenticated actor is required."));
        }

        var candidates = CollectCandidateIdentifiers(actor);

        // 1. Persisted OrganisationEnvelope lookup (matches OrgKey, ExternalOrganisationId, or any BoundActorId)
        if (candidates.Count > 0)
        {
            var storeResult = await envelopeStore.FindByActorIdAsync(candidates, cancellationToken);
            if (storeResult.IsFailure)
            {
                return storeResult.Error;
            }

            if (storeResult.Value is { Envelope: { } matchedEnvelope })
            {
                var actorType = ResolveActorType(
                    envelopeActorType: matchedEnvelope.ActorType,
                    resolvedOrgKey: matchedEnvelope.OrgKey,
                    candidates: candidates,
                    actor: actor,
                    configuredActorTypeMap: configuredActorTypeMap,
                    defaultActorType: defaultActorType);

                return ActorEnvelope.FromOrganisationEnvelope(
                    matchedEnvelope,
                    resolutionSource: "EnvelopeStore",
                    resolvedActorType: actorType);
            }
        }

        // 2. Configured ActorOrganisationMap lookup (allows config-driven canonical org consolidation)
        var mappedOrgKey = LookupMappedValue(configuredActorOrgMap, candidates);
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
                    var mappedActorType = ResolveActorType(
                        envelopeActorType: mappedEnvelope.ActorType,
                        resolvedOrgKey: mappedEnvelope.OrgKey,
                        candidates: candidates,
                        actor: actor,
                        configuredActorTypeMap: configuredActorTypeMap,
                        defaultActorType: defaultActorType);

                    return ActorEnvelope.FromOrganisationEnvelope(
                        mappedEnvelope,
                        resolutionSource: "EnvelopeStore",
                        resolvedActorType: mappedActorType);
                }

                var configActorType = ResolveActorType(
                    envelopeActorType: ActorType.Unknown,
                    resolvedOrgKey: normalisedMapped,
                    candidates: candidates,
                    actor: actor,
                    configuredActorTypeMap: configuredActorTypeMap,
                    defaultActorType: defaultActorType);

                return new ActorEnvelope(
                    OrgKey: normalisedMapped,
                    DisplayName: actor.ActorName ?? actor.SubscriptionName,
                    Status: OrganisationStatus.Active,
                    IsRegisteredEnvelope: true,
                    ResolutionSource: "ConfigMap",
                    ActorType: configActorType);
            }
        }

        // 3. Explicit identity-provider / gateway organisation claim
        var explicitOrgId = TryGetMetadata(actor, "organisationId");
        if (!string.IsNullOrWhiteSpace(explicitOrgId))
        {
            var normalisedClaim = OrganisationEnvelope.NormaliseOrgKey(explicitOrgId);
            if (!string.IsNullOrWhiteSpace(normalisedClaim))
            {
                var claimActorType = ResolveActorType(
                    envelopeActorType: ActorType.Unknown,
                    resolvedOrgKey: normalisedClaim,
                    candidates: candidates,
                    actor: actor,
                    configuredActorTypeMap: configuredActorTypeMap,
                    defaultActorType: defaultActorType);

                return new ActorEnvelope(
                    OrgKey: normalisedClaim,
                    DisplayName: actor.ActorName ?? actor.SubscriptionName,
                    Status: OrganisationStatus.Active,
                    IsRegisteredEnvelope: false,
                    ResolutionSource: "OrganisationClaim",
                    ActorType: claimActorType);
            }
        }

        // 4. Backwards-compatible fallback to ActorId / SubscriptionId
        var fallbackKey = actor.GetOwnerOrganisationKey();
        var fallbackActorType = ResolveActorType(
            envelopeActorType: ActorType.Unknown,
            resolvedOrgKey: fallbackKey,
            candidates: candidates,
            actor: actor,
            configuredActorTypeMap: configuredActorTypeMap,
            defaultActorType: defaultActorType);

        return new ActorEnvelope(
            OrgKey: fallbackKey,
            DisplayName: actor.ActorName ?? actor.SubscriptionName,
            Status: OrganisationStatus.Active,
            IsRegisteredEnvelope: false,
            ResolutionSource: "ActorIdFallback",
            ActorType: fallbackActorType);
    }

    private static ActorType ResolveActorType(
        ActorType envelopeActorType,
        string? resolvedOrgKey,
        IReadOnlyList<string> candidates,
        IActorContext actor,
        IReadOnlyDictionary<string, string>? configuredActorTypeMap,
        ActorType defaultActorType)
    {
        // 1. Persisted OrganisationEnvelope.ActorType (source of truth)
        if (envelopeActorType != ActorType.Unknown && Enum.IsDefined(envelopeActorType))
        {
            return envelopeActorType;
        }

        // 2. Configured ActorTypeMap (checks resolved orgKey first, then candidate identifiers)
        if (configuredActorTypeMap is { Count: > 0 })
        {
            var lookupKeys = new List<string>(candidates.Count + 1);
            if (!string.IsNullOrWhiteSpace(resolvedOrgKey))
            {
                lookupKeys.Add(resolvedOrgKey);
            }

            lookupKeys.AddRange(candidates);

            var mappedRaw = LookupMappedValue(configuredActorTypeMap, lookupKeys);
            if (TryParseActorType(mappedRaw, out var mappedType))
            {
                return mappedType;
            }
        }

        // 3. Identity-provider-verified actorType metadata claim/header
        if (TryParseActorType(TryGetMetadata(actor, "actorType"), out var claimType))
        {
            return claimType;
        }

        // 4. Verified OAuth application roles (e.g. "EDC.Surveyor" or "Surveyor")
        if (actor.Roles is { Count: > 0 })
        {
            foreach (var role in actor.Roles)
            {
                if (TryParseActorTypeFromRole(role, out var roleType))
                {
                    return roleType;
                }
            }
        }

        // 5. Configurable default (Surveyor for backwards-compatible migration, or Unknown for strict fail-closed)
        return Enum.IsDefined(defaultActorType) ? defaultActorType : ActorType.Unknown;
    }

    internal static bool TryParseActorType(string? raw, out ActorType actorType)
    {
        actorType = ActorType.Unknown;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (string.Equals(trimmed, "so", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "surveyor-organisation", StringComparison.OrdinalIgnoreCase))
        {
            actorType = ActorType.Surveyor;
            return true;
        }

        return Enum.TryParse(trimmed, ignoreCase: true, out actorType) &&
               actorType != ActorType.Unknown &&
               Enum.IsDefined(actorType);
    }

    private static bool TryParseActorTypeFromRole(string? role, out ActorType actorType)
    {
        actorType = ActorType.Unknown;
        if (string.IsNullOrWhiteSpace(role))
        {
            return false;
        }

        var trimmed = role.Trim();
        if (TryParseActorType(trimmed, out actorType))
        {
            return true;
        }

        var lastDot = trimmed.LastIndexOf('.');
        if (lastDot >= 0 && lastDot < trimmed.Length - 1)
        {
            return TryParseActorType(trimmed[(lastDot + 1)..], out actorType);
        }

        var lastColon = trimmed.LastIndexOf(':');
        if (lastColon >= 0 && lastColon < trimmed.Length - 1)
        {
            return TryParseActorType(trimmed[(lastColon + 1)..], out actorType);
        }

        return false;
    }

    private static List<string> CollectCandidateIdentifiers(IActorContext actor)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>(5);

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

        // Security: cryptographically verified OAuth2 client & actor identifiers ALWAYS take precedence
        // over gateway-forwarded organisationId headers so a spoofed header cannot hijack another tenant.
        AddIfPresent(TryGetMetadata(actor, "oauthClientId"));
        AddIfPresent(actor.ActorId);
        AddIfPresent(actor.SubscriptionId);
        AddIfPresent(TryGetMetadata(actor, "keyFingerprint"));
        AddIfPresent(TryGetMetadata(actor, "organisationId"));

        return list;
    }

    private static string? LookupMappedValue(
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
