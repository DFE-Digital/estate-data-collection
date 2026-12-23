using System.Text;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Infrastructure.Files.Validators;

/// <summary>
/// Validates PDF header version marker (<c>%PDF-1.x</c> or <c>%PDF-2.x</c>) within the leading header window.
/// </summary>
public sealed class PdfHeaderFileValidator : IFileValidator
{
    public const string Id = "pdf-header-validator";

    private static readonly IReadOnlyCollection<string> Extensions = [".pdf"];
    private static readonly IReadOnlyCollection<string> ContentTypes = ["application/pdf"];

    public string ValidatorId => Id;

    public IReadOnlyCollection<string> SupportedExtensions => Extensions;

    public IReadOnlyCollection<string> SupportedContentTypes => ContentTypes;

    public int Order => 20;

    public bool RequiresSeekableStream => false;

    public WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Id,
        DisplayName: "PDF Header Validator",
        Kind: ValidationEngineKinds.FileValidator,
        Description: "Validates PDF version header markers (%PDF-1.x / %PDF-2.x) on uploaded PDF documents.");

    public Task<Result<FileValidationOutcome>> ValidateAsync(
        FileInspectionInput input,
        Stream? seekableStream,
        CancellationToken cancellationToken = default)
    {
        var window = input.HeaderBytes.Span[..Math.Min(input.HeaderBytes.Length, 1024)];
        var markerIndex = window.IndexOf("%PDF-"u8);
        if (markerIndex < 0 || markerIndex + 8 > window.Length)
        {
            return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                "PDF header marker '%PDF-' with version number not found in leading 1024 bytes.")));
        }

        var versionSlice = Encoding.ASCII.GetString(window.Slice(markerIndex + 5, 3));
        var validVersion = versionSlice.Length == 3 &&
                           (versionSlice[0] is '1' or '2') &&
                           versionSlice[1] == '.' &&
                           char.IsAsciiDigit(versionSlice[2]);

        var outcome = validVersion
            ? FileValidationOutcome.Valid("application/pdf")
            : FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                $"Unrecognised PDF header version '{versionSlice}'.");

        return Task.FromResult(Result<FileValidationOutcome>.Success(outcome));
    }
}
