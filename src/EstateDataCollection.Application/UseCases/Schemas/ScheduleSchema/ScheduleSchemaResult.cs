using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.UseCases.Schemas.ScheduleSchema;

public sealed record ScheduleSchemaResult(
    string SchemaName,
    int Version,
    Node<SchemaLifecycleState> State,
    DateTimeOffset? EffectiveFromUtc,
    DateTimeOffset? EffectiveToUtc,
    string Sha256Hash,
    SchemaIdentifierConfig? IdentifierConfig = null,
    SchemaValidationPolicy? ValidationPolicy = null,
    SchemaFilePolicy? FilePolicy = null
);
