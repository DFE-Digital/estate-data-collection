using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Domain.Schema;

namespace EstateDataCollection.Application.Models.Files;

/// <summary>
/// Validated, normalised pre-flight attributes for an upload request.
/// </summary>
public sealed record ValidatedFileUploadPolicyInput(
    string OriginalFileName,
    string SanitisedFileName,
    string Extension,
    string DeclaredContentType,
    long DeclaredSizeBytes,
    string? Category,
    IReadOnlyDictionary<string, string>? ClientMetadata,
    EffectiveSchemaFilePolicy EffectivePolicy,
    SchemaFileCategoryPolicy? MatchedCategory);