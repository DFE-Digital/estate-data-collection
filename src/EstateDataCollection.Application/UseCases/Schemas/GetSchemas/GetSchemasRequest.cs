namespace EstateDataCollection.Application.UseCases.Schemas.GetSchemas;

public sealed record GetSchemasRequest(
    string? SchemaName = null,
    bool IncludeUnscheduled = false,
    bool IncludeActiveVersionFields = true,
    bool IncludeUpcoming = false,
    bool IncludeRetired = false
);
