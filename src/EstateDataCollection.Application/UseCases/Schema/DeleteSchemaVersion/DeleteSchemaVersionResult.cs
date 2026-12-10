using EstateDataCollection.Common;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.UseCases.Schema.DeleteSchemaVersion;

public sealed record DeleteSchemaVersionResult(
    string SchemaName,
    int Version,
    Node<SchemaLifecycleState> State,
    DateTimeOffset DeletedAtUtc,
    bool ErrorReportPreserved
);
