using EstateDataCollection.Common;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.UseCases.Schemas.IngestDraftSchema;

/// <summary>
/// Result of ingesting a draft schema/rules/ODCS contract from the draft-schemas container.
/// </summary>
public sealed record IngestDraftSchemaResult(
    string BlobPath,
    string SchemaName,
    int Version,
    bool Promoted,
    Node<DraftIngestionStatus> Status,
    Node<SchemaLifecycleState>? State = null,
    string? Sha256Hash = null,
    bool HasErrorReport = false,
    string? ErrorSummary = null,
    IReadOnlyDictionary<RuleSeverity, IReadOnlyList<ValidationError>>? Issues = null,
    string Group = ContractGroupNames.Default,
    string? SemanticVersion = null);
