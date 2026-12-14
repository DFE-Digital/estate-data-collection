using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Validation;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Infrastructure.Workflow.ReferenceData;

/// <summary>
/// Pure Null Object implementation of <see cref="IReferenceDataProvider"/> returning an empty dataset map
/// so callers never require nullable provider checks (ADR 0030).
/// </summary>
public sealed class NullReferenceDataProvider : IReferenceDataProvider
{
    private static readonly IReadOnlyDictionary<string, JsonNode?> EmptyDatasets =
        new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);

    public static NullReferenceDataProvider Instance { get; } = new();

    public Task<Result<IReadOnlyDictionary<string, JsonNode?>>> GetReferenceDatasetsAsync(
        SchemaMetadata metadata,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Result<IReadOnlyDictionary<string, JsonNode?>>.Success(EmptyDatasets));
    }
}
