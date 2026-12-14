using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.UseCases.Schemas.SignOffSchema;

public sealed record SignOffSchemaResult(
    string SchemaName,
    int Version,
    Node<SchemaLifecycleState> State,
    string SignedOffBy,
    DateTimeOffset SignedOffAtUtc
);
