using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Infrastructure.Files.Validators;

/// <summary>
/// Inspects OOXML (.docx/.xlsx/.pptx) ZIP central-directory headers and bounded <c>*.rels</c> relationships.
/// Enforces <see cref="FileInspectionInput.MaxOfficeZipEntries"/>, cumulative uncompressed size and
/// compression-ratio ceilings (ZIP-bomb protection), verifies <c>[Content_Types].xml</c> and expected OOXML
/// structure, and rejects embedded VBA/Excel 4.0 macros, ActiveX/OLE binaries, and external template relationships.
/// </summary>
public sealed class OoxmlMacroFileValidator : IFileValidator
{
    public const string Id = "ooxml-macro-validator";
    private const long MaxCumulativeUncompressedBytes = 250L * 1024L * 1024L;
    private const double MaxCompressionRatio = 100.0;
    private const long MinUncompressedBytesForRatioCheck = 1L * 1024L * 1024L;
    private const long MaxRelsEntryBytes = 256L * 1024L;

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
        Description: "Scans OOXML ZIP headers and .rels entries to enforce entry/size/ratio caps, verify [Content_Types].xml, and reject macros, OLE objects, and external relationships.");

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
            long cumulativeUncompressedBytes = 0;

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

                // ZIP-bomb protection: cap cumulative uncompressed size and extreme compression ratios.
                if (entry.Length < 0 || entry.Length > MaxCumulativeUncompressedBytes - cumulativeUncompressedBytes)
                {
                    return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                        FilePublicFailureCode.FileRejectedInvalidType,
                        FileMessages.GenericInvalidFailureReason,
                        $"OOXML archive uncompressed size exceeds platform ceiling ({MaxCumulativeUncompressedBytes:N0} bytes).")));
                }

                cumulativeUncompressedBytes += entry.Length;

                if (entry.Length >= MinUncompressedBytesForRatioCheck)
                {
                    var compressed = Math.Max(1L, entry.CompressedLength);
                    var ratio = (double)entry.Length / compressed;
                    if (ratio > MaxCompressionRatio)
                    {
                        return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                            FilePublicFailureCode.FileRejectedInvalidType,
                            FileMessages.GenericInvalidFailureReason,
                            $"OOXML archive entry '{normalisedName}' exceeds maximum compression ratio ({ratio:F1}:1 > {MaxCompressionRatio:F0}:1).")));
                    }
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
                        $"OOXML archive contains prohibited macro, OLE, or ActiveX entry '{normalisedName}'.")));
                }

                if (normalisedName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase) &&
                    HasProhibitedExternalRelationship(entry, out var externalTarget))
                {
                    return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                        FilePublicFailureCode.FileRejectedMacroDetected,
                        FileMessages.GenericInvalidFailureReason,
                        $"OOXML relationship entry '{normalisedName}' declares a prohibited external template/resource reference ('{externalTarget}').")));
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
               normalisedName.Contains("/macrosheets/", StringComparison.OrdinalIgnoreCase) ||
               normalisedName.StartsWith("macrosheets/", StringComparison.OrdinalIgnoreCase) ||
               normalisedName.Contains("/embeddings/", StringComparison.OrdinalIgnoreCase) ||
               (normalisedName.Contains("/activeX/", StringComparison.OrdinalIgnoreCase) &&
                normalisedName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasProhibitedExternalRelationship(ZipArchiveEntry entry, out string? externalTarget)
    {
        externalTarget = null;
        if (entry.Length <= 0 || entry.Length > MaxRelsEntryBytes)
        {
            return false;
        }

        try
        {
            using var stream = entry.Open();
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024,
                MaxCharactersInDocument = MaxRelsEntryBytes
            };
            using var reader = XmlReader.Create(stream, settings);
            var doc = XDocument.Load(reader);
            foreach (var rel in doc.Descendants().Where(e => string.Equals(e.Name.LocalName, "Relationship", StringComparison.OrdinalIgnoreCase)))
            {
                var targetMode = rel.Attribute("TargetMode")?.Value?.Trim();
                if (!string.Equals(targetMode, "External", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Allow benign hyperlinks, block remote attachedTemplate / oleObject / externalLink / subDocument / frame.
                var typeAttr = rel.Attribute("Type")?.Value ?? string.Empty;
                if (typeAttr.EndsWith("/hyperlink", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                externalTarget = rel.Attribute("Target")?.Value ?? "external";
                return true;
            }
        }
        catch
        {
            // Malformed .rels XML will be rejected if archive is invalid; ignore non-XML edge cases.
        }

        return false;
    }
}
