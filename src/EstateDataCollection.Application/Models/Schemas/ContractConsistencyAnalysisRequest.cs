using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Validation.Rules;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Models.Schemas;

/// <summary>
/// Consolidated input payload for <see cref="Abstraction.Schemas.IContractConsistencyAnalyser.Analyse(ContractConsistencyAnalysisRequest)"/>.
/// </summary>
public sealed record ContractConsistencyAnalysisRequest(
    string? RawSchemaJson,
    IReadOnlyList<BusinessRule>? Rules,
    ContractAnalyserProfile? Profile = null,
    SchemaValidationPolicy? ValidationPolicy = null,
    ValidationOptions? ValidationOptions = null,
    ContractGroupProfile? GroupProfile = null,
    SchemaFilePolicy? FilePolicy = null,
    FileManagementOptions? FileManagementOptions = null)
{
    public DialectAttachmentBag? DialectAttachments { get; init; }
    public string? ExternalSchemaJson { get; init; }
}
