using EstateDataCollection.Application.Models.Schemas;

namespace EstateDataCollection.Application.UseCases.Schemas.GetSchemas;

/// <summary>
/// Result returned when querying the public or admin schema catalogue.
/// </summary>
/// <param name="Schemas">Matching schema catalogue entries ordered by schema name.</param>
public sealed record GetSchemasResult(
    IReadOnlyList<SchemaCatalogueEntry> Schemas
);
