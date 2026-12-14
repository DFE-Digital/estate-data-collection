using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.UseCases.Schemas.DeleteSchemaVersion;

public sealed record DeleteSchemaVersionResult(
    string SchemaName,
    int Version,
    Node<SchemaLifecycleState> State,
    DateTimeOffset DeletedAtUtc,
    bool ErrorReportPreserved
);
