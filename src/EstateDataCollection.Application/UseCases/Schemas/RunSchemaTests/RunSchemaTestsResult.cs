namespace EstateDataCollection.Application.UseCases.Schemas.RunSchemaTests;

public sealed record RunSchemaTestsResult(
    DateTimeOffset ExecutedAtUtc,
    string AppVersion,
    int TotalSchemasChecked,
    int PassedCount,
    int FailedCount,
    IReadOnlyList<SchemaTestSuiteItemResult> Results);
