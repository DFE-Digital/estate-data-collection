using System.Text.Json.Nodes;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Abstraction.Schemas;

public sealed record SchemaVerificationExtras(
    DialectAttachmentBag? DialectAttachments = null,
    string? RawReferenceDataYaml = null,
    string? ExternalSchemaJson = null);

public interface ISchemaVerificationService : IApplication
{
    Task<Result<SchemaVerificationResult>> VerifyCandidateSchemaAsync(
        string? rawSchemaJson,
        string? rawRulesJson,
        IReadOnlyList<string> sampleValidPayloads,
        IReadOnlyList<string> sampleInvalidPayloads,
        SchemaIdentifierConfig? identifierConfig = null,
        CancellationToken cancellationToken = default,
        SchemaValidationPolicy? validationPolicy = null,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures = null,
        ContractGroupProfile? groupProfile = null);

    Task<Result<SchemaVerificationResult>> VerifyCandidateSchemaAsync(
        string? rawSchemaJson,
        string? rawRulesJson,
        IReadOnlyList<string> sampleValidPayloads,
        IReadOnlyList<string> sampleInvalidPayloads,
        SchemaIdentifierConfig? identifierConfig,
        CancellationToken cancellationToken,
        SchemaValidationPolicy? validationPolicy,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures,
        ContractGroupProfile? groupProfile,
        SchemaFilePolicy? filePolicy)
    {
        return VerifyCandidateSchemaAsync(
            rawSchemaJson,
            rawRulesJson,
            sampleValidPayloads,
            sampleInvalidPayloads,
            identifierConfig,
            cancellationToken,
            validationPolicy,
            ambientFixtures,
            groupProfile);
    }

    Task<Result<SchemaVerificationResult>> VerifyCandidateSchemaAsync(
        string? rawSchemaJson,
        string? rawRulesJson,
        IReadOnlyList<string> sampleValidPayloads,
        IReadOnlyList<string> sampleInvalidPayloads,
        SchemaIdentifierConfig? identifierConfig,
        CancellationToken cancellationToken,
        SchemaValidationPolicy? validationPolicy,
        IReadOnlyDictionary<string, JsonNode?>? ambientFixtures,
        ContractGroupProfile? groupProfile,
        SchemaFilePolicy? filePolicy,
        SchemaVerificationExtras? extras)
    {
        return filePolicy is not null
            ? VerifyCandidateSchemaAsync(
                rawSchemaJson,
                rawRulesJson,
                sampleValidPayloads,
                sampleInvalidPayloads,
                identifierConfig,
                cancellationToken,
                validationPolicy,
                ambientFixtures,
                groupProfile,
                filePolicy)
            : VerifyCandidateSchemaAsync(
                rawSchemaJson,
                rawRulesJson,
                sampleValidPayloads,
                sampleInvalidPayloads,
                identifierConfig,
                cancellationToken,
                validationPolicy,
                ambientFixtures,
                groupProfile);
    }
}
