namespace EstateDataCollection.Domain.Organisations;

/// <summary>
/// Resolved per-request organisation envelope attached to <c>IActorContext</c>
/// after resolving authenticated caller identity against persisted <see cref="OrganisationEnvelope"/>
/// records, configured mappings, or identity-provider organisation claims.
/// </summary>
public sealed record ActorEnvelope(
    string OrgKey,
    string? DisplayName,
    OrganisationStatus Status,
    bool IsRegisteredEnvelope,
    string ResolutionSource,
    string? StatusReason = null,
    IReadOnlyList<string>? AllowedSchemas = null,
    IReadOnlyList<string>? AllowedEstablishmentIdentifiers = null,
    ActorType ActorType = ActorType.Unknown,
    IReadOnlyList<string>? AllowedContractGroups = null)
{
    public bool IsActive => Status == OrganisationStatus.Active;

    public bool IsSchemaAllowed(string? schemaName)
    {
        if (AllowedSchemas is null || AllowedSchemas.Count == 0)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(schemaName))
        {
            return false;
        }

        var trimmed = schemaName.Trim();
        return AllowedSchemas.Any(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public bool IsContractGroupAllowed(string? contractGroup)
    {
        if (AllowedContractGroups is null || AllowedContractGroups.Count == 0)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(contractGroup))
        {
            return false;
        }

        var trimmed = contractGroup.Trim();
        return AllowedContractGroups.Any(g => string.Equals(g, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public bool IsEstablishmentAllowed(string? identifierValue)
    {
        if (AllowedEstablishmentIdentifiers is null || AllowedEstablishmentIdentifiers.Count == 0)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(identifierValue))
        {
            return false;
        }

        var trimmed = identifierValue.Trim();
        return AllowedEstablishmentIdentifiers.Any(id => string.Equals(id, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public static ActorEnvelope FromOrganisationEnvelope(
        OrganisationEnvelope envelope,
        string resolutionSource = "EnvelopeStore",
        ActorType? resolvedActorType = null)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var effectiveActorType = envelope.ActorType != ActorType.Unknown
            ? envelope.ActorType
            : resolvedActorType ?? ActorType.Unknown;

        return new ActorEnvelope(
            OrgKey: envelope.OrgKey,
            DisplayName: envelope.DisplayName,
            Status: envelope.Status,
            IsRegisteredEnvelope: true,
            ResolutionSource: resolutionSource,
            StatusReason: envelope.StatusReason,
            AllowedSchemas: envelope.AllowedSchemas,
            AllowedEstablishmentIdentifiers: envelope.AllowedEstablishmentIdentifiers,
            ActorType: effectiveActorType,
            AllowedContractGroups: envelope.AllowedContractGroups);
    }
}
