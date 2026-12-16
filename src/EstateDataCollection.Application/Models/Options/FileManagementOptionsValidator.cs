using EstateDataCollection.Domain.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Models.Options;

/// <summary>
/// Startup validator for <see cref="FileManagementOptions"/> enforcing cross-field limits and
/// preventing always-denied file extensions from entering the platform allowlist.
/// </summary>
public sealed class FileManagementOptionsValidator : IValidateOptions<FileManagementOptions>
{
    public ValidateOptionsResult Validate(string? name, FileManagementOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();

        if (!Enum.IsDefined(options.Provider))
        {
            errors.Add($"Files:Provider '{options.Provider}' is not a valid FileStorageProviderKind value.");
        }

        if (!Enum.IsDefined(options.DefaultUnsafeFilePolicy))
        {
            errors.Add($"Files:DefaultUnsafeFilePolicy '{options.DefaultUnsafeFilePolicy}' is not valid.");
        }

        if (!Enum.IsDefined(options.DefaultInvalidFilePolicy))
        {
            errors.Add($"Files:DefaultInvalidFilePolicy '{options.DefaultInvalidFilePolicy}' is not valid.");
        }

        if (!Enum.IsDefined(options.ReadAuditMode))
        {
            errors.Add($"Files:ReadAuditMode '{options.ReadAuditMode}' is not valid.");
        }

        if (options.MaxFileSizeMb > options.MaxSubmissionTotalSizeMb)
        {
            errors.Add("Files:MaxFileSizeMb cannot exceed Files:MaxSubmissionTotalSizeMb.");
        }

        if (options.MaxFilesPerSubmission > options.MaxTotalEnvelopesPerSubmission)
        {
            errors.Add("Files:MaxFilesPerSubmission cannot exceed Files:MaxTotalEnvelopesPerSubmission.");
        }

        if (options.Download is null)
        {
            errors.Add("Files:Download configuration section cannot be null.");
        }
        else if (options.Download.MaxStreamSizeMb.HasValue && options.Download.MaxStreamSizeMb.Value <= 0)
        {
            errors.Add("Files:Download:MaxStreamSizeMb must be greater than 0 when specified.");
        }

        if (options.AllowedFileTypes is { Count: > 0 })
        {
            foreach (var (rawKey, mimes) in options.AllowedFileTypes)
            {
                if (string.IsNullOrWhiteSpace(rawKey))
                {
                    errors.Add("Files:AllowedFileTypes cannot contain a blank extension key.");
                    continue;
                }

                var normalised = SchemaFileCategoryPolicy.NormaliseExtension(rawKey);
                if (FileManagementOptions.AlwaysDeniedExtensions.Contains(normalised))
                {
                    errors.Add($"Files:AllowedFileTypes cannot permit always-denied extension '{normalised}'.");
                }

                if (mimes is null || !mimes.Any(m => !string.IsNullOrWhiteSpace(m)))
                {
                    errors.Add($"Files:AllowedFileTypes['{normalised}'] must declare at least one MIME content type.");
                }
            }
        }

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }
}
