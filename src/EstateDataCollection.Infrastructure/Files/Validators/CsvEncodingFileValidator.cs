using System.Buffers;
using System.Text;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Infrastructure.Files.Validators;

/// <summary>
/// Validates CSV uploads are valid UTF-8/ASCII text free of binary NUL bytes without requiring seeking.
/// </summary>
public sealed class CsvEncodingFileValidator : IFileValidator
{
    public const string Id = "csv-encoding-validator";

    private static readonly IReadOnlyCollection<string> Extensions = [".csv"];
    private static readonly IReadOnlyCollection<string> ContentTypes = ["text/csv"];
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public string ValidatorId => Id;

    public IReadOnlyCollection<string> SupportedExtensions => Extensions;

    public IReadOnlyCollection<string> SupportedContentTypes => ContentTypes;

    public int Order => 20;

    public bool RequiresSeekableStream => false;

    public WorkflowEngineDescriptor Descriptor { get; } = new(
        EngineId: Id,
        DisplayName: "CSV Encoding Validator",
        Kind: ValidationEngineKinds.FileValidator,
        Description: "Validates CSV files are valid UTF-8/ASCII text free of binary NUL bytes.");

    public Task<Result<FileValidationOutcome>> ValidateAsync(
        FileInspectionInput input,
        Stream? seekableStream,
        CancellationToken cancellationToken = default)
    {
        var bytes = input.HeaderBytes.Span;
        if (bytes.IsEmpty)
        {
            return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                "CSV file is empty.")));
        }

        if (bytes.IndexOf((byte)0x00) >= 0)
        {
            return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                "CSV file contains NUL (0x00) bytes indicative of binary content.")));
        }

        // Skip optional UTF-8 BOM
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            bytes = bytes[3..];
        }

        // If header window truncated mid-file, trim up to 3 trailing incomplete UTF-8 continuation bytes.
        var isTruncatedWindow = input.ActualSizeBytes > input.HeaderBytes.Length;
        if (isTruncatedWindow)
        {
            bytes = TrimTrailingIncompleteUtf8Sequence(bytes);
        }

        try
        {
            var decoded = StrictUtf8.GetString(bytes);
            if (string.IsNullOrWhiteSpace(decoded))
            {
                return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                    FilePublicFailureCode.FileRejectedInvalidType,
                    FileMessages.GenericInvalidFailureReason,
                    "CSV file contains only whitespace.")));
            }

            return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Valid("text/csv")));
        }
        catch (DecoderFallbackException ex)
        {
            return Task.FromResult(Result<FileValidationOutcome>.Success(FileValidationOutcome.Invalid(
                FilePublicFailureCode.FileRejectedInvalidType,
                FileMessages.GenericInvalidFailureReason,
                $"CSV file is not valid UTF-8/ASCII text: {ex.Message}")));
        }
    }

    private static ReadOnlySpan<byte> TrimTrailingIncompleteUtf8Sequence(ReadOnlySpan<byte> span)
    {
        // Walk back up to 3 bytes to drop a trailing incomplete multi-byte UTF-8 rune split across buffer edge.
        var check = Math.Min(span.Length, 4);
        for (var back = 1; back <= check; back++)
        {
            var b = span[^back];
            if ((b & 0x80) == 0)
            {
                return span;
            }

            if ((b & 0xC0) == 0xC0)
            {
                var expectedLen = (b & 0xE0) == 0xC0 ? 2 : (b & 0xF0) == 0xE0 ? 3 : 4;
                return back < expectedLen ? span[..^back] : span;
            }
        }

        return span;
    }
}
