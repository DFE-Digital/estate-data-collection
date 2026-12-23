namespace EstateDataCollection.Common.Messages;

public static class FileMessages
{
    public const string FileUploadsGloballyDisabled =
        "File uploads are currently disabled by platform configuration.";

    public const string FileNameRequired =
        "A non-empty file name is required.";

    public const string FileNameMissingExtension =
        "File name must include a file extension (for example, '.pdf' or '.jpg').";

    public const string FileNamePathTraversalDetected =
        "File name must not contain directory separators or path traversal segments.";

    public const string FileNameTooLong =
        "File name exceeds the maximum permitted length of 255 characters.";

    public const string FileSizeMustBePositive =
        "Declared file size must be greater than 0 bytes.";

    public const string FileContentTypeRequired =
        "A declared MIME content type is required.";

    public const string ClientMetadataDisabled =
        "Client metadata tags are disabled by platform configuration.";

    public static string TooManyClientMetadataEntries(int maxEntries) =>
        $"Client metadata cannot exceed {maxEntries} entries.";

    public static string ExtensionAlwaysDenied(string extension) =>
        $"File extension '{extension}' is explicitly prohibited by platform security policy.";

    public static string ExtensionNotAllowedByPlatform(string extension) =>
        $"File extension '{extension}' is not permitted by platform policy.";

    public static string ExtensionNotAllowedBySchema(string extension, string schemaName, int schemaVersion) =>
        $"File extension '{extension}' is not permitted by schema '{schemaName}' v{schemaVersion}.";

    public static string ContentTypeNotAllowedForExtension(string contentType, string extension) =>
        $"Content type '{contentType}' is not permitted for file extension '{extension}'.";

    public static string FileExceedsMaxSize(long declaredSizeBytes, long maxSizeBytes) =>
        $"Declared file size ({declaredSizeBytes:N0} bytes) exceeds the maximum permitted size of {maxSizeBytes:N0} bytes.";

    public static string ActiveFileCountQuotaExceeded(int activeCount, int maxFiles) =>
        $"Submission already has {activeCount} active file(s), reaching the maximum permitted limit of {maxFiles}.";

    public static string TotalEnvelopeCapExceeded(int totalEnvelopes, int maxTotalEnvelopes) =>
        $"Submission has reached the maximum lifetime file envelope cap of {maxTotalEnvelopes} ({totalEnvelopes} recorded).";

    public static string CumulativeSubmissionSizeExceeded(long projectedTotalBytes, long maxTotalBytes) =>
        $"Uploading this file would bring the submission's total attachment size to {projectedTotalBytes:N0} bytes, exceeding the maximum permitted {maxTotalBytes:N0} bytes.";

    public static string CategoryFileCountExceeded(string category, int activeInCategory, int maxFiles) =>
        $"Category '{category}' already has {activeInCategory} active file(s), reaching its maximum permitted limit of {maxFiles}.";

    public static string AwaitingUploadAndDefenderScan(Guid fileId) =>
        $"Upload initialised for file '{fileId}'; awaiting direct upload to Landing Storage and Microsoft Defender malware scan.";

    public static string FilePendingScanNextStep(int pendingCount, string filesUrl) =>
        $"Wait for {pendingCount} file attachment(s) to finish uploading and security scanning, then poll {filesUrl}.";

    public static string FileStaleScanNextStep(int staleCount, string filesUrl) =>
        $"{staleCount} file attachment(s) have exceeded the scan timeout. Dismiss affected file(s) via DELETE and re-upload (check {filesUrl}).";

    public static string FileRejectedBlocksFinalisationNextStep(int blockedCount, string filesUrl) =>
        $"Dismiss {blockedCount} rejected (unsafe or invalid) file attachment(s) via DELETE before finalising (inspect {filesUrl}).";

    public const string GenericUnsafeFailureReason =
        "The uploaded file failed automated security scanning and was automatically removed.";

    public const string GenericInvalidFailureReason =
        "The uploaded file failed content or format validation and was automatically removed.";

    public const string GenericScanFailedReason =
        "Automated security scanning could not be completed for this file. Please delete and re-upload.";

    public const string GenericUploadExpiredReason =
        "The upload window expired before any file content was received.";

    public const string FileNotDownloadableState =
        "File content can only be downloaded once the file has passed security scanning and reached Ready state.";

    public const string FileDownloadDraftOnlyRestriction =
        "File content downloads are only permitted while the submission is in Draft state.";

    public static string FileDownloadExceedsStreamLimit(long actualSizeBytes, long maxStreamBytes) =>
        $"File size ({actualSizeBytes:N0} bytes) exceeds the configured download streaming limit of {maxStreamBytes:N0} bytes.";

    public const string FileStorageNotConfiguredReason =
        "Landing blob storage is not configured or failed runtime validation.";
}
