using System.IO.Compression;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Infrastructure.Files.Validators;

/// <summary>
/// Inspects OOXML (.docx/.xlsx/.pptx) ZIP central-directory headers without decompressing any entries.
/// Enforces <see cref="FileInspectionInput.MaxOfficeZipEntries"/> (ZIP-bomb protection), verifies
/// <c>[Content_Types].xml</c> and expected OOXML structure, and rejects embedded VBA macros or ActiveX binaries.
/// </summary>
public sealed class OoxmlMacroFileValidator : IFileValidator
{
    public const string Id = "ooxml-macro-validator";

    private static readonly IReadOnlyCollection<string> Extensions = [".docx", ".xlsx", ".pptx"];

    private static readonly IReadOnlyCollection<string> ContentTypes =
    [
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.openxmlformats-officedocument.presentationml.presentation"
    ];

    public string ValidatorId => Id;

    public IReadOnlyCollection<string> SupportedExtensions => Extensions;

    public IReadOnlyCollection<string> SupportedContentTypes => ContentTypes;

    public int Order => 20;

    public bool RequiresSeekableStream => true;

    public WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Id,
        DisplayName: "OOXML Macro & Archive Structure Validator",
        Kind: ValidationEngineKinds.FileValidator,
        Description: "Scans OOXML ZIP central-directory headers (no decompression) to enforce entry limits, verify [Content_Types].xml, and reject VBA macros.");

    public Task<Result<FileValidationOutcome>> ValidateAsync(
        FileInspectionInput input,
        Stream? seekableStream,
        CancellationToken cancellationToken = default)
    {
        if (seekableStream is null || !seekableStream.CanSeek)
        {
            return Task.FromResult(Result<FileValidationOutcome>.Failure(
                Error.Failure(ErrorCodes.StorageReadFailed, new { Message = "A seekable stream is required for OOXML validation." })));
        }

        try
        {
            seekableStream.Position = 0;
            using var archive = new ZipArchive(seekableStream, ZipArchiveMode.Read, leaveOpen: true);

            var entryCount = archive.Entries.Count;
            if (entryCount == 0)
            {
                return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                    FilePublicFailureCode.FileRejectedInvalidType,
                    FileMessages.GenericInvalidFailureReason,
                    "OOXML archive contains zero entries.")));
            }

            if (entryCount > input.MaxOfficeZipEntries)
            {
                return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                    FilePublicFailureCode.FileRejectedInvalidType,
                    FileMessages.GenericInvalidFailureReason,
                    $"OOXML archive entry count ({entryCount}) exceeds platform ceiling ({input.MaxOfficeZipEntries}).")));
            }

            var hasContentTypes = false;
            var expectedPrefix = input.Extension.Trim().ToLowerInvariant() switch
            {
                ".docx" => "word/",
                ".xlsx" => "xl/",
                ".pptx" => "ppt/",
                _ => null
            };
            var hasExpectedRoot = expectedPrefix is null;

            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var normalisedName = entry.FullName.Replace('\\', '/');

                if (normalisedName.Contains("../", StringComparison.Ordinal) ||
                    normalisedName.StartsWith("/", StringComparison.Ordinal))
                {
                    return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                        FilePublicFailureCode.FileRejectedInvalidType,
                        FileMessages.GenericInvalidFailureReason,
                        $"OOXML archive contains unsafe path-traversal entry '{normalisedName}'.")));
                }

                if (string.Equals(normalisedName, "[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
                {
                    hasContentTypes = true;
                }

                if (expectedPrefix is not null &&
                    normalisedName.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    hasExpectedRoot = true;
                }

                if (IsMacroOrActiveXEntry(normalisedName))
                {
                    return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                        FilePublicFailureCode.FileRejectedMacroDetected,
                        FileMessages.GenericInvalidFailureReason,
                        $"OOXML archive contains prohibited macro or ActiveX entry '{normalisedName}'.")));
                }
            }

            if (!hasContentTypes || !hasExpectedRoot)
            {
                return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                    FilePublicFailureCode.FileRejectedInvalidType,
                    FileMessages.GenericInvalidFailureReason,
                    $"Archive is not a valid '{input.Extension}' OOXML package (hasContentTypes={hasContentTypes}, hasExpectedRoot={hasExpectedRoot}).")));
            }

            return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Valid()));
        }
        catch (InvalidDataException ex)
        {
            return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                $"Corrupt or invalid OOXML ZIP archive: {ex.Message}")));
        }
    }

    private static bool IsMacroOrActiveXEntry(string normalisedName)
    {
        return normalisedName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase) ||
               normalisedName.EndsWith("vbaData.xml", StringComparison.OrdinalIgnoreCase) ||
               normalisedName.Contains("/macros/", StringComparison.OrdinalIgnoreCase) ||
               normalisedName.StartsWith("macros/", StringComparison.OrdinalIgnoreCase) ||
               (normalisedName.Contains("/activeX/", StringComparison.OrdinalIgnoreCase) &&
                normalisedName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase));
    }
}
