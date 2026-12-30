using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation.Schemas;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.UseCases.Schemas.GetSchemas;

public sealed class GetSchemasUseCase(
    ISchemaRegistry schemaRegistry,
    GetSchemasUseCaseInstrumentation instrumentation,
    IActorContext? actorContext = null
) : IUseCase<GetSchemasResult, GetSchemasRequest>
{
    public async Task<Result<GetSchemasResult>> ExecuteAsync(
        GetSchemasRequest request,
        CancellationToken cancellationToken = default)
    {
        instrumentation.ListingSchemaCatalogue(
            request.SchemaName,
            request.IncludeUnscheduled,
            request.IncludeUpcoming,
            request.IncludeRetired);

        var listResult = await schemaRegistry.ListSchemasAsync(request.SchemaName, cancellationToken);
        if (listResult.IsFailure)
        {
            return listResult.Error;
        }

        var now = DateTimeOffset.UtcNow;
        var envelope = actorContext?.ActorEnvelope;
        var filtered = listResult.Value
            .Where(m => m.IsVisibleForDiscovery(
                now,
                includeUnscheduled: request.IncludeUnscheduled,
                includeUpcoming: request.IncludeUpcoming,
                includeRetired: request.IncludeRetired))
            .Where(m => envelope is null ||
                        (envelope.IsContractGroupAllowed(m.Group) && envelope.IsSchemaAllowed(m.Name)))
            .ToList();

        if (!string.IsNullOrWhiteSpace(request.SchemaName) && filtered.Count == 0)
        {
            return Error.NotFound(ErrorCodes.SchemaNotFound, new { SchemaName = request.SchemaName, Version = "any" });
        }

        var entries = filtered
            .GroupBy(
                m => (Group: ContractGroupNames.Normalise(m.Group), Name: m.Name),
                GroupAndNameComparer.Instance)
            .OrderBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Key.Group, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var orderedVersions = group
                    .OrderByDescending(m => m.Version)
                    .ToList();

                var activeMeta = orderedVersions.FirstOrDefault(m => m.IsActiveAt(now));

                var versionSummaries = orderedVersions
                    .Select(m => new SchemaVersionSummary(
                        SchemaName: m.Name,
                        Version: m.Version,
                        State: m.GetEffectiveStateAt(now).ToNode(),
                        EffectiveFromUtc: m.EffectiveFromUtc,
                        EffectiveToUtc: m.EffectiveToUtc,
                        IsActiveNow: m.IsActiveAt(now),
                        CanAcceptTraffic: m.CanAcceptTrafficAt(now),
                        Sha256Hash: m.Sha256Hash,
                        CreatedAtUtc: m.CreatedAtUtc,
                        IdentifierConfig: m.IdentifierConfig,
                        LastTestRunAtUtc: m.LastTestRunAtUtc,
                        LastTestRunAppVersion: m.LastTestRunAppVersion,
                        LastTestRunPassed: m.LastTestRunPassed,
                        LastTestRunWarnings: m.LastTestRunWarnings,
                        HasErrorReport: m.HasErrorReport,
                        ErrorSummary: m.ErrorSummary,
                        SignedOffBy: m.SignedOffBy,
                        SignedOffAtUtc: m.SignedOffAtUtc,
                        DeletedAtUtc: m.DeletedAtUtc,
                        FilePolicy: m.FilePolicy))
                    .ToList();

                var activeFields = request.IncludeActiveVersionFields && activeMeta is not null
                    ? JsonSchemaFieldExtractor.ExtractFields(activeMeta.RawJsonSchema)
                    : null;

                return new SchemaCatalogueEntry(
                    SchemaName: group.Key.Name,
                    ActiveVersion: activeMeta?.Version,
                    Versions: versionSummaries,
                    ActiveVersionFields: activeFields);
            })
            .ToList();

        instrumentation.SchemaCatalogueReturned(entries.Count);
        return new GetSchemasResult(entries);
    }

    private sealed class GroupAndNameComparer : IEqualityComparer<(string Group, string Name)>
    {
        public static readonly GroupAndNameComparer Instance = new();

        public bool Equals((string Group, string Name) x, (string Group, string Name) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Group, y.Group) &&
            StringComparer.OrdinalIgnoreCase.Equals(x.Name, y.Name);

        public int GetHashCode((string Group, string Name) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Group),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }
}
