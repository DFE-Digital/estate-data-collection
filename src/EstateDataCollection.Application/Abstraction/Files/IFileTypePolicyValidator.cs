using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Abstraction.Files;

/// <summary>
/// Validates upload filenames, MIME types, extensions, categories, client metadata, and monotonic
/// schema-versus-platform policy ceilings prior to SAS minting.
/// </summary>
public interface IFileTypePolicyValidator : IApplication
{
    Result<ValidatedFileUploadPolicyInput> ValidateUploadRequest(
        string? fileName,
        string? contentType,
        long sizeBytes,
        string? category,
        IReadOnlyDictionary<string, string>? clientMetadata,
        SchemaMetadata schemaMetadata);

    Result<(string SanitisedFileName, string Extension)> ValidateAndSanitiseFileName(string? fileName);
}
