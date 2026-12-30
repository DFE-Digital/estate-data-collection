using System.Text;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Files;

/// <summary>
/// Enforces filename sanitisation, platform security allowlists and always-denied lists,
/// per-schema extension/category narrowing, client metadata constraints, and monotonic size ceilings.
/// </summary>
public sealed class FileTypePolicyValidator(
    IOptions<FileManagementOptions> options
) : IFileTypePolicyValidator
{
    private readonly FileManagementOptions _options =
        (options ?? throw new ArgumentNullException(nameof(options))).Value;

    public Result<(string SanitisedFileName, string Extension)> ValidateAndSanitiseFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return Error.Validation(ErrorCodes.FileNameInvalid, new { Message = FileMessages.FileNameRequired });
        }

        var trimmed = fileName.Trim();
        if (trimmed.Length > 255)
        {
            return Error.Validation(ErrorCodes.FileNameInvalid, new { Message = FileMessages.FileNameTooLong });
        }

        if (trimmed.Contains('/') ||
            trimmed.Contains('\\') ||
            trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Any(c => c == '\0' || char.IsControl(c)))
        {
            return Error.Validation(ErrorCodes.FileNameInvalid, new { Message = FileMessages.FileNamePathTraversalDetected });
        }

        var lastDot = trimmed.LastIndexOf('.');
        if (lastDot <= 0 || lastDot == trimmed.Length - 1)
        {
            return Error.Validation(ErrorCodes.FileNameInvalid, new { Message = FileMessages.FileNameMissingExtension });
        }

        var rawExt = trimmed[lastDot..].ToLowerInvariant();
        if (rawExt.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '.'))
        {
            return Error.Validation(ErrorCodes.FileNameInvalid, new { Message = FileMessages.FileNameMissingExtension });
        }

        var baseName = trimmed[..lastDot];
        var sb = new StringBuilder(trimmed.Length);
        foreach (var ch in baseName)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or ' ')
            {
                sb.Append(ch == ' ' ? '_' : ch);
            }
            else
            {
                sb.Append('_');
            }
        }

        var cleanedBase = sb.ToString().Trim('.', '_', ' ');
        if (string.IsNullOrWhiteSpace(cleanedBase))
        {
            cleanedBase = "file";
        }

        var sanitised = $"{cleanedBase}{rawExt}";
        if (sanitised.Length > 255)
        {
            var maxBaseLen = Math.Max(1, 255 - rawExt.Length);
            sanitised = $"{cleanedBase[..Math.Min(cleanedBase.Length, maxBaseLen)]}{rawExt}";
        }

        return (sanitised, rawExt);
    }

    public Result<ValidatedFileUploadPolicyInput> ValidateUploadRequest(
        string? fileName,
        string? contentType,
        long sizeBytes,
        string? category,
        IReadOnlyDictionary<string, string>? clientMetadata,
        SchemaMetadata schemaMetadata)
    {
        ArgumentNullException.ThrowIfNull(schemaMetadata);

        if (!_options.Enabled)
        {
            return Error.Forbidden(ErrorCodes.FileUploadInitFailed.ToString(), FileMessages.FileUploadsGloballyDisabled);
        }

        var effectivePolicy = _options.ResolveEffectivePolicy(schemaMetadata.FilePolicy);
        if (!effectivePolicy.Enabled)
        {
            return Error.Validation(
                ErrorCodes.SubmissionFilesNotAllowedForSchema,
                new { SchemaName = schemaMetadata.Name, schemaMetadata.Version });
        }

        var nameResult = ValidateAndSanitiseFileName(fileName);
        if (nameResult.IsFailure)
        {
            return nameResult.Error;
        }

        var (sanitisedFileName, extension) = nameResult.Value;

        if (sizeBytes <= 0)
        {
            return Error.Validation(ErrorCodes.FileTooLarge, new { Message = FileMessages.FileSizeMustBePositive });
        }

        if (string.IsNullOrWhiteSpace(contentType))
        {
            return Error.Validation(ErrorCodes.FileTypeNotAllowed, new { Message = FileMessages.FileContentTypeRequired });
        }

        var normalisedContentType = NormaliseContentType(contentType);

        // 1. Always-denied extensions can never be permitted by any config or schema.
        if (FileManagementOptions.AlwaysDeniedExtensions.Contains(extension))
        {
            return Error.Validation(
                ErrorCodes.FileTypeNotAllowed,
                new { Message = FileMessages.ExtensionAlwaysDenied(extension) });
        }

        // 2. Platform allowlist & MIME pairing check.
        var platformAllowed = _options.GetEffectiveAllowedFileTypes();
        if (!platformAllowed.TryGetValue(extension, out var allowedMimes))
        {
            return Error.Validation(
                ErrorCodes.FileTypeNotAllowed,
                new { Message = FileMessages.ExtensionNotAllowedByPlatform(extension) });
        }

        if (!allowedMimes.Contains(normalisedContentType, StringComparer.OrdinalIgnoreCase))
        {
            return Error.Validation(
                ErrorCodes.FileTypeNotAllowed,
                new { Message = FileMessages.ContentTypeNotAllowedForExtension(normalisedContentType, extension) });
        }

        // 3. Schema allowed-extension narrowing check (strict subset of platform).
        if (effectivePolicy.SchemaAllowedExtensions is { Count: > 0 } schemaAllowed &&
            !schemaAllowed.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            return Error.Validation(
                ErrorCodes.FileTypeNotAllowed,
                new { Message = FileMessages.ExtensionNotAllowedBySchema(extension, schemaMetadata.Name, schemaMetadata.Version) });
        }

        // 4. Category resolution & category-level narrowing.
        SchemaFileCategoryPolicy? matchedCategory = null;
        string? trimmedCategory = string.IsNullOrWhiteSpace(category) ? null : category.Trim();
        if (effectivePolicy.Categories is { Count: > 0 } categories)
        {
            if (!string.IsNullOrWhiteSpace(trimmedCategory))
            {
                matchedCategory = categories.FirstOrDefault(c =>
                    string.Equals(c.Name, trimmedCategory, StringComparison.OrdinalIgnoreCase));

                if (matchedCategory is null)
                {
                    return Error.Validation(
                        ErrorCodes.FileCategoryNotAllowed,
                        new
                        {
                            Category = trimmedCategory,
                            SchemaName = schemaMetadata.Name,
                            schemaMetadata.Version
                        });
                }

                trimmedCategory = matchedCategory.Name;

                if (matchedCategory.AllowedExtensions is { Count: > 0 } categoryExtensions &&
                    !categoryExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                {
                    return Error.Validation(
                        ErrorCodes.FileTypeNotAllowed,
                        new
                        {
                            Message = $"File extension '{extension}' is not permitted for category '{matchedCategory.Name}'."
                        });
                }
            }
        }

        // 5. Monotonic per-file size ceiling check (platform + schema + category).
        var effectiveMaxFileBytes = effectivePolicy.MaxFileSizeBytes;
        if (matchedCategory?.MaxFileSizeMb is > 0)
        {
            var categoryMaxBytes = (long)matchedCategory.MaxFileSizeMb.Value * 1024L * 1024L;
            effectiveMaxFileBytes = Math.Min(effectiveMaxFileBytes, categoryMaxBytes);
        }

        if (sizeBytes > effectiveMaxFileBytes)
        {
            return Error.Validation(
                ErrorCodes.FileTooLarge,
                new { Message = FileMessages.FileExceedsMaxSize(sizeBytes, effectiveMaxFileBytes) });
        }

        // 6. Client metadata validation.
        Dictionary<string, string>? sanitisedMetadata = null;
        if (clientMetadata is { Count: > 0 })
        {
            if (!_options.AllowClientMetadata)
            {
                return Error.Validation(
                    ErrorCodes.FileNameInvalid,
                    new { Message = FileMessages.ClientMetadataDisabled });
            }

            if (clientMetadata.Count > _options.MaxClientMetadataEntries)
            {
                return Error.Validation(
                    ErrorCodes.FileQuotaExceeded,
                    new { Message = FileMessages.TooManyClientMetadataEntries(_options.MaxClientMetadataEntries) });
            }

            const int maxClientMetadataKeyLength = 64;
            const int maxClientMetadataValueLength = 512;

            sanitisedMetadata = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in clientMetadata)
            {
                if (string.IsNullOrWhiteSpace(k))
                {
                    continue;
                }

                var trimmedKey = k.Trim();
                var trimmedVal = (v ?? string.Empty).Trim();

                if (trimmedKey.Length > maxClientMetadataKeyLength)
                {
                    return Error.Validation(
                        ErrorCodes.FileNameInvalid,
                        new { Message = $"Client metadata key exceeds maximum allowed length of {maxClientMetadataKeyLength} characters." });
                }

                if (trimmedVal.Length > maxClientMetadataValueLength)
                {
                    return Error.Validation(
                        ErrorCodes.FileNameInvalid,
                        new { Message = $"Client metadata value for '{trimmedKey}' exceeds maximum allowed length of {maxClientMetadataValueLength} characters." });
                }

                sanitisedMetadata[trimmedKey] = trimmedVal;
            }
        }

        return new ValidatedFileUploadPolicyInput(
            OriginalFileName: fileName!.Trim(),
            SanitisedFileName: sanitisedFileName,
            Extension: extension,
            DeclaredContentType: normalisedContentType,
            DeclaredSizeBytes: sizeBytes,
            Category: trimmedCategory,
            ClientMetadata: sanitisedMetadata is { Count: > 0 } ? sanitisedMetadata : null,
            EffectivePolicy: effectivePolicy,
            MatchedCategory: matchedCategory);
    }

    private static string NormaliseContentType(string rawContentType)
    {
        var trimmed = rawContentType.Trim();
        var semicolonIndex = trimmed.IndexOf(';');
        if (semicolonIndex >= 0)
        {
            trimmed = trimmed[..semicolonIndex].Trim();
        }

        return trimmed.ToLowerInvariant();
    }
}
