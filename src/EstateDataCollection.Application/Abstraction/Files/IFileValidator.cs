using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;

namespace EstateDataCollection.Application.Abstraction.Files;

/// <summary>
/// Pluggable post-scan file content/structural validator auto-discovered via Scrutor and orchestrated
/// by <see cref="IFileValidatorCoordinator"/> (mirrors <see cref="Validation.IQualityRuleEngine"/>; ADR 0033).
/// </summary>
public interface IFileValidator : IInfrastructure
{
    /// <summary>
    /// Unique kebab-case validator identifier (e.g. "magic-byte-validator", "ooxml-macro-validator").
    /// </summary>
    string ValidatorId { get; }

    /// <summary>
    /// Lowercase file extensions this validator applies to (e.g. <c>[".docx", ".xlsx"]</c>), or <c>["*"]</c> for all types.
    /// </summary>
    IReadOnlyCollection<string> SupportedExtensions { get; }

    /// <summary>
    /// Optional MIME types this validator applies to, or <c>["*"]</c>.
    /// </summary>
    IReadOnlyCollection<string> SupportedContentTypes { get; }

    /// <summary>
    /// Ascending execution order within <see cref="IFileValidatorCoordinator"/> (e.g. 10 = magic bytes, 20 = format/macro).
    /// </summary>
    int Order { get; }

    /// <summary>
    /// True when the validator requires a seekable <see cref="Stream"/> (e.g. ZIP central-directory scanning).
    /// When false, the validator inspects <see cref="FileInspectionInput.HeaderBytes"/> with zero seeking or spooling.
    /// </summary>
    bool RequiresSeekableStream { get; }

    WorkflowEngineDescriptor Descriptor { get; }

    Task<Result<FileValidationOutcome>> ValidateAsync(
        FileInspectionInput input,
        Stream? seekableStream,
        CancellationToken cancellationToken = default);
}
