using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Abstraction.Schemas;

/// <summary>
/// Evaluates platform-owned SemVer ingestion policies and Validated -> Active governance checks
/// for a schema's configured <see cref="ContractGroupProfile"/> (ADR 0029).
/// </summary>
public interface ISchemaUpdatePolicyEvaluator : IApplication
{
    SchemaIngestionPolicyDecision EvaluateIngestion(
        ContractGroupProfile groupProfile,
        string schemaName,
        string? incomingSemanticVersion,
        IReadOnlyList<SchemaMetadata> existingVersions,
        int? requestedInternalVersion = null);

    SchemaActivationPolicyDecision EvaluateActivation(
        ContractGroupProfile groupProfile,
        SchemaMetadata targetSchema,
        DateTimeOffset? requestedEffectiveFromUtc,
        DateTimeOffset? requestedEffectiveToUtc,
        SchemaLifecycleState? requestedState,
        IReadOnlyList<SchemaMetadata> existingVersions,
        ActiveVersionConflictResolution? conflictResolution = null,
        bool confirmMissingEffectiveDate = false,
        DateTimeOffset? nowUtc = null);
}
