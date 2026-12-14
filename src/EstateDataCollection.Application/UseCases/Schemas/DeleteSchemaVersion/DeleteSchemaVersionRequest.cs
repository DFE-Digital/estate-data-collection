namespace EstateDataCollection.Application.UseCases.Schemas.DeleteSchemaVersion;

public sealed record DeleteSchemaVersionRequest(
    string SchemaName,
    int Version
);
