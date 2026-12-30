using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.UseCases.Schemas.ScheduleSchema;

/// <summary>
/// Request to assign or update effective dates (EffectiveFromUtc / EffectiveToUtc), lifecycle state,
/// per-schema-version identifier configuration, validation policy, or file policy for an already-ingested
/// schema version via the Internal Admin API.
/// </summary>
public sealed record ScheduleSchemaRequest(
    string SchemaName,
    int Version,
    DateTimeOffset? EffectiveFromUtc = null,
    DateTimeOffset? EffectiveToUtc = null,
    SchemaLifecycleAction? LifecycleAction = null,
    SchemaIdentifierConfig? IdentifierConfig = null,
    SchemaValidationPolicy? ValidationPolicy = null,
    ActiveVersionConflictResolution? ConflictResolution = null,
    bool ConfirmMissingEffectiveDate = false,
    SchemaFilePolicy? FilePolicy = null
)
{
    public SchemaValidationPolicyPatch? ValidationPolicyPatch { get; init; }
    public bool ClearValidationPolicy { get; init; }
}
