using System.Text;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Infrastructure.Files.Validators;

/// <summary>
/// Zero-dependency <see cref="ReadOnlySpan{T}"/> magic-byte verifier rejecting spoofed executables/scripts/SVG
/// and validating binary file headers against their declared extension (ADR 0033).
/// </summary>
public sealed class MagicByteFileValidator : IFileValidator
{
    public const string Id = "magic-byte-validator";

    private static readonly IReadOnlyCollection<string> Wildcard = ["*"];

    public string ValidatorId => Id;

    public IReadOnlyCollection<string> SupportedExtensions => Wildcard;

    public IReadOnlyCollection<string> SupportedContentTypes => Wildcard;

    public int Order => 10;

    public bool RequiresSeekableStream => false;

    public WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Id,
        DisplayName: "Magic-Byte Signature Validator",
        Kind: ValidationEngineKinds.FileValidator,
        Description: "Verifies binary file signatures against declared extensions and rejects disguised executables, scripts, or SVG payloads.");

    public Task<Result<FileValidationOutcome>> ValidateAsync(
        FileInspectionInput input,
        Stream? seekableStream,
        CancellationToken cancellationToken = default)
    {
        var header = input.HeaderBytes.Span;
        if (header.IsEmpty)
        {
            return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                "Empty file header (0 bytes).")));
        }

        if (LooksLikeDisallowedExecutableOrScript(header, out var detectedDanger))
        {
            return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                $"File '{input.SanitisedFileName}' matches prohibited {detectedDanger} signature.")));
        }

        var ext = input.Extension.Trim().ToLowerInvariant();
        var outcome = ext switch
        {
            ".jpg" or ".jpeg" => CheckJpeg(header, ext),
            ".png" => CheckPng(header, ext),
            ".webp" => CheckWebP(header, ext),
            ".heic" or ".heif" => CheckHeif(header, ext),
            ".tif" or ".tiff" => CheckTiff(header, ext),
            ".pdf" => CheckPdf(header, ext),
            ".docx" => CheckZipOoxml(header, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ext),
            ".xlsx" => CheckZipOoxml(header, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ext),
            ".pptx" => CheckZipOoxml(header, "application/vnd.openxmlformats-officedocument.presentationml.presentation", ext),
            ".dwg" => CheckDwg(header, ext),
            ".ifc" => CheckIfc(header, ext),
            ".csv" => FileValidationOutcome.Valid("text/csv"),
            ".dxf" => FileValidationOutcome.Valid("image/vnd.dxf"),
            ".geojson" => FileValidationOutcome.Valid("application/geo+json"),
            _ => FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                $"Unsupported file extension '{ext}' in magic-byte validator.")
        };

        return Task.FromResult(Result<FileValidationOutcome>.Success(outcome));
    }

    private static bool LooksLikeDisallowedExecutableOrScript(ReadOnlySpan<byte> header, out string reason)
    {
        // PE/MZ Windows executable (.exe, .dll, .scr, .com)
        if (header.Length >= 2 && header[0] == (byte)'M' && header[1] == (byte)'Z')
        {
            reason = "PE/MZ executable";
            return true;
        }

        // ELF Linux executable
        if (header.Length >= 4 && header[0] == 0x7F && header[1] == (byte)'E' && header[2] == (byte)'L' && header[3] == (byte)'F')
        {
            reason = "ELF binary executable";
            return true;
        }

        // Mach-O executables (32/64-bit, big/little endian, fat binary)
        if (header.Length >= 4 &&
            ((header[0] == 0xFE && header[1] == 0xED && header[2] == 0xFA && (header[3] == 0xCE || header[3] == 0xCF)) ||
             ((header[0] == 0xCE || header[0] == 0xCF) && header[1] == 0xFA && header[2] == 0xED && header[3] == 0xFE) ||
             (header[0] == 0xCA && header[1] == 0xFE && header[2] == 0xBA && header[3] == 0xBE)))
        {
            reason = "Mach-O / Java class binary";
            return true;
        }

        // Unix shebang script (#!)
        if (header.Length >= 2 && header[0] == (byte)'#' && header[1] == (byte)'!')
        {
            reason = "shell script (shebang)";
            return true;
        }

        // Disguised SVG or HTML/script payload
        var probeLen = Math.Min(header.Length, 512);
        var probe = Encoding.UTF8.GetString(header[..probeLen]).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (probe.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
            (probe.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&
             probe.Contains("<svg", StringComparison.OrdinalIgnoreCase)) ||
            probe.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) ||
            probe.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
            probe.StartsWith("<script", StringComparison.OrdinalIgnoreCase))
        {
            reason = "SVG/HTML/script markup";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    private static FileValidationOutcome CheckJpeg(ReadOnlySpan<byte> h, string ext) =>
        h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF
            ? FileValidationOutcome.Valid("image/jpeg")
            : Mismatch(ext, "JPEG (FF D8 FF)");

    private static FileValidationOutcome CheckPng(ReadOnlySpan<byte> h, string ext) =>
        h.Length >= 8 &&
        h[0] == 0x89 && h[1] == 0x50 && h[2] == 0x4E && h[3] == 0x47 &&
        h[4] == 0x0D && h[5] == 0x0A && h[6] == 0x1A && h[7] == 0x0A
            ? FileValidationOutcome.Valid("image/png")
            : Mismatch(ext, "PNG (89 50 4E 47 0D 0A 1A 0A)");

    private static FileValidationOutcome CheckWebP(ReadOnlySpan<byte> h, string ext) =>
        h.Length >= 12 &&
        h[0] == (byte)'R' && h[1] == (byte)'I' && h[2] == (byte)'F' && h[3] == (byte)'F' &&
        h[8] == (byte)'W' && h[9] == (byte)'E' && h[10] == (byte)'B' && h[11] == (byte)'P'
            ? FileValidationOutcome.Valid("image/webp")
            : Mismatch(ext, "WebP (RIFF....WEBP)");

    private static FileValidationOutcome CheckHeif(ReadOnlySpan<byte> h, string ext)
    {
        if (h.Length >= 12 &&
            h[4] == (byte)'f' && h[5] == (byte)'t' && h[6] == (byte)'y' && h[7] == (byte)'p')
        {
            var brand = Encoding.ASCII.GetString(h.Slice(8, 4));
            if (brand is "heic" or "heix" or "hevc" or "hevx" or "mif1" or "msf1" or "heif")
            {
                return FileValidationOutcome.Valid(ext == ".heif" ? "image/heif" : "image/heic");
            }
        }

        return Mismatch(ext, "HEIC/HEIF (....ftyp[heic|mif1|heif])");
    }

    private static FileValidationOutcome CheckTiff(ReadOnlySpan<byte> h, string ext)
    {
        var isLittleEndian = h.Length >= 4 && h[0] == 0x49 && h[1] == 0x49 && h[2] == 0x2A && h[3] == 0x00;
        var isBigEndian = h.Length >= 4 && h[0] == 0x4D && h[1] == 0x4D && h[2] == 0x00 && h[3] == 0x2A;
        return isLittleEndian || isBigEndian
            ? FileValidationOutcome.Valid("image/tiff")
            : Mismatch(ext, "TIFF (II*\\0 or MM\\0*)");
    }

    private static FileValidationOutcome CheckPdf(ReadOnlySpan<byte> h, string ext)
    {
        var searchWindow = h[..Math.Min(h.Length, 1024)];
        return searchWindow.IndexOf("%PDF-"u8) >= 0
            ? FileValidationOutcome.Valid("application/pdf")
            : Mismatch(ext, "PDF (%PDF-)");
    }

    private static FileValidationOutcome CheckZipOoxml(ReadOnlySpan<byte> h, string mimeType, string ext)
    {
        var isZip = h.Length >= 4 && h[0] == 0x50 && h[1] == 0x4B &&
                    ((h[2] == 0x03 && h[3] == 0x04) || (h[2] == 0x05 && h[3] == 0x06));
        return isZip
            ? FileValidationOutcome.Valid(mimeType)
            : Mismatch(ext, "OOXML ZIP (PK\\x03\\x04)");
    }

    private static FileValidationOutcome CheckDwg(ReadOnlySpan<byte> h, string ext) =>
        h.Length >= 6 &&
        h[0] == (byte)'A' && h[1] == (byte)'C' && h[2] == (byte)'1' && h[3] == (byte)'0' &&
        char.IsAsciiDigit((char)h[4]) && char.IsAsciiDigit((char)h[5])
            ? FileValidationOutcome.Valid("application/acad")
            : Mismatch(ext, "AutoCAD DWG (AC10xx)");

    private static FileValidationOutcome CheckIfc(ReadOnlySpan<byte> h, string ext)
    {
        var probe = Encoding.UTF8.GetString(h[..Math.Min(h.Length, 256)]).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return probe.StartsWith("ISO-10303-21;", StringComparison.Ordinal)
            ? FileValidationOutcome.Valid("application/x-step")
            : Mismatch(ext, "IFC STEP (ISO-10303-21;)");
    }

    private static FileValidationOutcome Mismatch(string ext, string expected) =>
        FileValidationOutcome.Invalid(
            FilePublicFailureCode.FileRejectedInvalidType,
            FileMessages.GenericInvalidFailureReason,
            $"Magic-byte mismatch for extension '{ext}'; expected {expected} signature.");
}
