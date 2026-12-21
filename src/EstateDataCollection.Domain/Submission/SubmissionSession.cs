using System.Text.Json.Serialization;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Domain.Submission;

public sealed class SubmissionSession
{
    public required Guid SubmissionId { get; init; }
    public required string SchemaName { get; init; }
    public required int SchemaVersion { get; init; }
    public string SchemaGroup { get; init; } = ContractGroupNames.Default;
    public string? InitialSemanticVersion { get; init; }
    public string? PinnedVersionPattern { get; init; }
    public string? OwnerOrgKey { get; init; }
    public string? CreatedByActorId { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    [JsonInclude]
    public int? ResolvedSchemaVersion { get; private set; }

    [JsonInclude]
    public string? ResolvedSemanticVersion { get; private set; }

    [JsonIgnore]
    public int EffectiveSchemaVersion => ResolvedSchemaVersion ?? SchemaVersion;

    [JsonInclude]
    public string? IdentifierType { get; private set; }

    [JsonInclude]
    public string? IdentifierValue { get; private set; }

    [JsonInclude]
    public DateTimeOffset? FinalisedAtUtc { get; private set; }

    [JsonInclude]
    public string? ProcessedBundlePrefix { get; private set; }

    public bool IsFinalised => FinalisedAtUtc.HasValue;

    public static SubmissionSession Create(
        string schemaName,
        int schemaVersion,
        string? schemaGroup = null,
        string? initialSemanticVersion = null,
        string? pinnedVersionPattern = null,
        string? ownerOrgKey = null,
        string? createdByActorId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(schemaVersion);

        var normalisedSemVer = string.IsNullOrWhiteSpace(initialSemanticVersion)
            ? null
            : initialSemanticVersion.Trim();

        return new SubmissionSession
        {
            SubmissionId = Guid.CreateVersion7(),
            SchemaName = schemaName,
            SchemaVersion = schemaVersion,
            SchemaGroup = ContractGroupNames.Normalise(schemaGroup),
            InitialSemanticVersion = normalisedSemVer,
            PinnedVersionPattern = string.IsNullOrWhiteSpace(pinnedVersionPattern)
                ? null
                : pinnedVersionPattern.Trim(),
            OwnerOrgKey = string.IsNullOrWhiteSpace(ownerOrgKey)
                ? null
                : ownerOrgKey.Trim(),
            CreatedByActorId = string.IsNullOrWhiteSpace(createdByActorId)
                ? null
                : createdByActorId.Trim(),
            ResolvedSchemaVersion = schemaVersion,
            ResolvedSemanticVersion = normalisedSemVer
        };
    }

    public void RecordResolvedSchemaVersion(int resolvedSchemaVersion, string? resolvedSemanticVersion = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(resolvedSchemaVersion);
        ResolvedSchemaVersion = resolvedSchemaVersion;
        ResolvedSemanticVersion = string.IsNullOrWhiteSpace(resolvedSemanticVersion)
            ? null
            : resolvedSemanticVersion.Trim();
    }

    public void AssignIdentifier(string? identifierType, string? identifierValue)
    {
        IdentifierType = string.IsNullOrWhiteSpace(identifierType) ? null : identifierType.Trim();
        IdentifierValue = string.IsNullOrWhiteSpace(identifierValue) ? null : identifierValue.Trim();
    }

    public void Finalise(string? processedBundlePrefix = null)
    {
        FinalisedAtUtc = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(processedBundlePrefix))
        {
            var normalised = processedBundlePrefix.Trim().TrimStart('/');
            ProcessedBundlePrefix = normalised.EndsWith('/') ? normalised : $"{normalised}/";
        }
    }
}
