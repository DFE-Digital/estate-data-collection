using System.Text;
using System.Text.Json.Serialization;
using EstateDataCollection.Common.Converters;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Domain.Organisations;

/// <summary>
/// Permanent per-organisation (Surveyor Organisation / M2M consumer) envelope stored under
/// Core <c>organisations/envelopes/{orgKey}.json</c>.
/// Decouples canonical organisation identity (<see cref="OrgKey"/>) from rotating OAuth 2.0 client IDs
/// and FaUAPI subscription keys, aligns with DfE Sign-In ("Works with") organisation identifiers,
/// and provides central suspension/revocation, schema scoping, and future Phase 3 webhook anchoring.
/// </summary>
public sealed record OrganisationEnvelope
{
    public const int CurrentEnvelopeVersion = 1;

    public int EnvelopeVersion { get; init; } = CurrentEnvelopeVersion;

    /// <summary>
    /// Canonical lowercase, blob-path-safe organisation identifier (e.g. <c>so-acme-estates</c>).
    /// </summary>
    public required string OrgKey { get; init; }

    /// <summary>
    /// Human-readable organisation name displayed in Admin UI (<c>/manage/alerts</c>, <c>/manage/submissions</c>)
    /// and submission audit trails.
    /// </summary>
    public required string DisplayName { get; init; }

    [JsonConverter(typeof(FallbackStringEnumJsonConverter<OrganisationStatus>))]
    public OrganisationStatus Status { get; init; } = OrganisationStatus.Active;

    public string? StatusReason { get; init; }

    /// <summary>
    /// Optional canonical DfE Sign-In ("Works with") organisation identifier (GUID/URN) once populated
    /// by gateway or OAuth claims.
    /// </summary>
    public string? DsiOrganisationId { get; init; }

    /// <summary>
    /// Bound external credential identifiers mapped to this canonical organisation — OAuth 2.0 <c>azp</c>/<c>appid</c>/<c>oid</c>,
    /// FaUAPI <c>subscriptionId</c>, or non-reversible <c>fauapi-key:{12hex}</c> fingerprints.
    /// Allows credential rotation or multiple client apps under one stable <see cref="OrgKey"/>.
    /// </summary>
    public IReadOnlyList<string> BoundActorIds { get; init; } = [];

    /// <summary>
    /// Optional allowlist of schema names this organisation is permitted to create submissions against.
    /// When null or empty, all active public schemas are permitted.
    /// </summary>
    public IReadOnlyList<string>? AllowedSchemas { get; init; }

    /// <summary>
    /// Optional allowlist of establishment identifiers (e.g. URN / LAEstab from DSI "Works with")
    /// scoping which establishments this organisation may submit on behalf of.
    /// </summary>
    public IReadOnlyList<string>? AllowedEstablishmentIdentifiers { get; init; }

    public IReadOnlyDictionary<string, string>? Metadata { get; init; }

    public DateTimeOffset CreatedAtUtc { get; init; }

    public DateTimeOffset UpdatedAtUtc { get; init; }

    public string? UpdatedBy { get; init; }

    [JsonIgnore]
    public bool IsActive => Status == OrganisationStatus.Active;

    public static OrganisationEnvelope Create(
        string orgKey,
        string displayName,
        DateTimeOffset utcNow,
        IEnumerable<string>? boundActorIds = null,
        string? dsiOrganisationId = null,
        IEnumerable<string>? allowedSchemas = null,
        IEnumerable<string>? allowedEstablishmentIdentifiers = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        string? updatedBy = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orgKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        return new OrganisationEnvelope
        {
            EnvelopeVersion = CurrentEnvelopeVersion,
            OrgKey = NormaliseOrgKey(orgKey),
            DisplayName = displayName.Trim(),
            Status = OrganisationStatus.Active,
            DsiOrganisationId = string.IsNullOrWhiteSpace(dsiOrganisationId) ? null : dsiOrganisationId.Trim(),
            BoundActorIds = NormaliseDistinctList(boundActorIds) ?? [],
            AllowedSchemas = NormaliseDistinctList(allowedSchemas),
            AllowedEstablishmentIdentifiers = NormaliseDistinctList(allowedEstablishmentIdentifiers),
            Metadata = metadata is { Count: > 0 }
                ? new Dictionary<string, string>(metadata, StringComparer.Ordinal)
                : null,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow,
            UpdatedBy = string.IsNullOrWhiteSpace(updatedBy) ? null : updatedBy.Trim()
        };
    }

    public bool MatchesCandidate(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        var trimmed = candidate.Trim();

        if (string.Equals(OrgKey, trimmed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(OrgKey, NormaliseOrgKey(trimmed), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(DsiOrganisationId) &&
            string.Equals(DsiOrganisationId, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return BoundActorIds.Any(id => string.Equals(id, trimmed, StringComparison.OrdinalIgnoreCase));
    }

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

    public OrganisationEnvelope Suspend(string? reason, DateTimeOffset utcNow, string? updatedBy = null) =>
        this with
        {
            Status = OrganisationStatus.Suspended,
            StatusReason = string.IsNullOrWhiteSpace(reason) ? StatusReason : reason.Trim(),
            UpdatedAtUtc = utcNow,
            UpdatedBy = string.IsNullOrWhiteSpace(updatedBy) ? UpdatedBy : updatedBy.Trim()
        };

    public OrganisationEnvelope Revoke(string? reason, DateTimeOffset utcNow, string? updatedBy = null) =>
        this with
        {
            Status = OrganisationStatus.Revoked,
            StatusReason = string.IsNullOrWhiteSpace(reason) ? StatusReason : reason.Trim(),
            UpdatedAtUtc = utcNow,
            UpdatedBy = string.IsNullOrWhiteSpace(updatedBy) ? UpdatedBy : updatedBy.Trim()
        };

    public OrganisationEnvelope Activate(DateTimeOffset utcNow, string? updatedBy = null) =>
        this with
        {
            Status = OrganisationStatus.Active,
            StatusReason = null,
            UpdatedAtUtc = utcNow,
            UpdatedBy = string.IsNullOrWhiteSpace(updatedBy) ? UpdatedBy : updatedBy.Trim()
        };

    public OrganisationEnvelope Normalise() =>
        this with
        {
            OrgKey = NormaliseOrgKey(OrgKey),
            DisplayName = DisplayName.Trim(),
            StatusReason = string.IsNullOrWhiteSpace(StatusReason) ? null : StatusReason.Trim(),
            DsiOrganisationId = string.IsNullOrWhiteSpace(DsiOrganisationId) ? null : DsiOrganisationId.Trim(),
            BoundActorIds = NormaliseDistinctList(BoundActorIds) ?? [],
            AllowedSchemas = NormaliseDistinctList(AllowedSchemas),
            AllowedEstablishmentIdentifiers = NormaliseDistinctList(AllowedEstablishmentIdentifiers),
            UpdatedBy = string.IsNullOrWhiteSpace(UpdatedBy) ? null : UpdatedBy.Trim()
        };

    public Result ValidateDefinition()
    {
        var errors = new List<ValidationError>();

        if (string.IsNullOrWhiteSpace(OrgKey) || string.IsNullOrWhiteSpace(NormaliseOrgKey(OrgKey)))
        {
            errors.Add(new ValidationError("orgKey", "Organisation key is required and must contain alphanumeric characters."));
        }

        if (string.IsNullOrWhiteSpace(DisplayName))
        {
            errors.Add(new ValidationError("displayName", "Organisation display name is required."));
        }

        if (!Enum.IsDefined(Status))
        {
            errors.Add(new ValidationError("status", $"Unknown organisation status '{Status}'."));
        }

        return errors.Count > 0
            ? Error.Validation("Organisation.InvalidEnvelope", "Organisation envelope is invalid.", errors)
            : Result.Success();
    }

    public static string NormaliseOrgKey(string? rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(rawKey.Length);
        var lastWasDash = false;
        foreach (var ch in rawKey.Trim())
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch == '_')
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastWasDash = false;
            }
            else if (ch is '-' or ':' or '.' or ' ' or '/' or '\\')
            {
                if (!lastWasDash && sb.Length > 0)
                {
                    sb.Append('-');
                    lastWasDash = true;
                }
            }
        }

        var cleaned = sb.ToString().Trim('-');
        return cleaned.Length > 128 ? cleaned[..128] : cleaned;
    }

    private static IReadOnlyList<string>? NormaliseDistinctList(IEnumerable<string>? values)
    {
        if (values is null)
        {
            return null;
        }

        var normalised = values
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return normalised.Length > 0 ? normalised : null;
    }
}
