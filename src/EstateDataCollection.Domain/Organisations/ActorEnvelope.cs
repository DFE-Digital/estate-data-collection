namespace EstateDataCollection.Domain.Organisations;

/// <summary>
/// Resolved per-request organisation/surveyor envelope attached to <c>IActorContext</c>
/// after resolving OAuth 2.0 / FaUAPI caller identity against persisted <see cref="OrganisationEnvelope"/>
/// records, configured mappings, or DSI organisation claims.
/// </summary>
public sealed record ActorEnvelope(
    string OrgKey,
    string? DisplayName,
    OrganisationStatus Status,
    bool IsRegisteredEnvelope,
    string ResolutionSource,
    string? StatusReason = null,
    IReadOnlyList<string>? AllowedSchemas = null,
    IReadOnlyList<string>? AllowedEstablishmentIdentifiers = null)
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

    public static ActorEnvelope FromOrganisationEnvelope(
        OrganisationEnvelope envelope,
        string resolutionSource = "EnvelopeStore")
    {
        ArgumentNullException.ThrowIfNull(envelope);

        return new ActorEnvelope(
            OrgKey: envelope.OrgKey,
            DisplayName: envelope.DisplayName,
            Status: envelope.Status,
            IsRegisteredEnvelope: true,
            ResolutionSource: resolutionSource,
            StatusReason: envelope.StatusReason,
            AllowedSchemas: envelope.AllowedSchemas,
            AllowedEstablishmentIdentifiers: envelope.AllowedEstablishmentIdentifiers);
    }
}
