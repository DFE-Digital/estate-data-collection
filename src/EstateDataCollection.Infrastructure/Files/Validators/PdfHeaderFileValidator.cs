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

    private static readonly byte[][] ForbiddenPdfActionMarkers =
    [
        "/JavaScript"u8.ToArray(),
        "/Launch"u8.ToArray(),
        "/OpenAction"u8.ToArray(),
        "/RichMedia"u8.ToArray(),
        "/JS "u8.ToArray(),
        "/JS("u8.ToArray(),
        "/JS<"u8.ToArray(),
        "/JS\r"u8.ToArray(),
        "/JS\n"u8.ToArray()
    ];

    public bool RequiresSeekableStream => true;

    public WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Id,
        DisplayName: "PDF Header Validator",
        Kind: ValidationEngineKinds.FileValidator,
        Description: "Validates PDF version header markers (%PDF-1.x / %PDF-2.x) and blocks active script/launch actions on uploaded PDF documents.");

    public async Task<Result<FileValidationOutcome>> ValidateAsync(
        FileInspectionInput input,
        Stream? seekableStream,
        CancellationToken cancellationToken = default)
    {
        var window = input.HeaderBytes.Span[..Math.Min(input.HeaderBytes.Length, 1024)];
        var markerIndex = window.IndexOf("%PDF-"u8);
        if (markerIndex < 0 || markerIndex + 8 > window.Length)
        {
            return FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                "PDF header marker '%PDF-' with version number not found in leading 1024 bytes.");
        }

        var versionSlice = Encoding.ASCII.GetString(window.Slice(markerIndex + 5, 3));
        var validVersion = versionSlice.Length == 3 &&
                           (versionSlice[0] is '1' or '2') &&
                           versionSlice[1] == '.' &&
                           char.IsAsciiDigit(versionSlice[2]);

        if (!validVersion)
        {
            return FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                $"Unrecognised PDF header version '{versionSlice}'.");
        }

        var detectedAction = seekableStream is not null
            ? await DetectForbiddenActionAsync(seekableStream, cancellationToken)
            : DetectForbiddenActionInSpan(input.HeaderBytes.Span);

        if (detectedAction is not null)
        {
            return FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedMacroDetected,
                FileMessages.GenericInvalidFailureReason,
                $"PDF contains disallowed active action token '{detectedAction}'.");
        }

        return FileValidationOutcome.Valid("application/pdf");
    }

    private static string? DetectForbiddenActionInSpan(ReadOnlySpan<byte> data)
    {
        foreach (var marker in ForbiddenPdfActionMarkers)
        {
            if (data.IndexOf(marker) >= 0)
            {
                return Encoding.ASCII.GetString(marker).TrimEnd();
            }
        }

        return null;
    }

    private static async Task<string?> DetectForbiddenActionAsync(Stream stream, CancellationToken cancellationToken)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        const int chunkSize = 64 * 1024;
        const int overlap = 32;
        var buffer = new byte[chunkSize + overlap];
        var carried = 0;

        while (true)
        {
            var bytesRead = await stream.ReadAsync(buffer.AsMemory(carried, chunkSize), cancellationToken);
            if (bytesRead == 0)
            {
                break;
            }

            var total = carried + bytesRead;
            var hit = DetectForbiddenActionInSpan(buffer.AsSpan(0, total));
            if (hit is not null)
            {
                return hit;
            }

            carried = Math.Min(overlap, total);
            Buffer.BlockCopy(buffer, total - carried, buffer, 0, carried);
        }

        return null;
    }
}
