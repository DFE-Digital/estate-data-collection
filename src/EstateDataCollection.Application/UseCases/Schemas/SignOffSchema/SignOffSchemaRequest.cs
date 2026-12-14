namespace EstateDataCollection.Application.UseCases.Schemas.SignOffSchema;

public sealed record SignOffSchemaRequest(
    string SchemaName,
    int Version,
    string SignedOffBy
);
