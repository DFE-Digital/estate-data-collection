using System.Text.Json.Serialization;
using EstateDataCollection.Common.Messages;

namespace EstateDataCollection.Domain.Files;

/// <summary>
/// Permanent submission file attachment envelope stored in Core Storage at
/// <c>payloads/{submissionId}/files/meta/{fileId}.json</c> (ADR 0023, ADR 0033).
/// Envelopes are never hard-deleted; Public API responses project safe redacted DTOs excluding internal
/// Defender malware names, quarantine paths, and raw storage blob locations.
/// </summary>
public sealed class SubmissionFileEnvelope
{
    public int EnvelopeVersion { get; init; } = 1;
    public required Guid FileId { get; init; }
    public required Guid SubmissionId { get; init; }
    public Guid? InitExecutionId { get; init; }
    public required string OwnerOrgKey { get; init; }
    public string? UploadedByActorId { get; init; }
    public string? CorrelationId { get; init; }

    // Declared upload inputs
    public required string OriginalFileName { get; init; }
    public required string SanitisedFileName { get; init; }
    public required string Extension { get; init; }
    public required string DeclaredContentType { get; init; }
    public required long DeclaredSizeBytes { get; init; }
    public string? Category { get; init; }
    public IReadOnlyDictionary<string, string>? ClientMetadata { get; init; }

    // Lifecycle & timestamps
    [JsonInclude]
    public SubmissionFileStatus Status { get; private set; } = SubmissionFileStatus.AwaitingUpload;

    [JsonInclude]
    public FileBinaryState BinaryState { get; private set; } = FileBinaryState.None;

    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required DateTimeOffset UploadExpiresAtUtc { get; init; }

    [JsonInclude]
    public DateTimeOffset? UploadedAtUtc { get; private set; }

    [JsonInclude]
    public DateTimeOffset? ScanCompletedAtUtc { get; private set; }

    [JsonInclude]
    public DateTimeOffset? ReadyAtUtc { get; private set; }

    [JsonInclude]
    public DateTimeOffset? PromotedAtUtc { get; private set; }

    [JsonInclude]
    public DateTimeOffset? DeletedAtUtc { get; private set; }

    [JsonInclude]
    public DateTimeOffset? BinaryDeletedAtUtc { get; private set; }

    [JsonInclude]
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    // Post-scan verified properties
    [JsonInclude]
    public long? ActualSizeBytes { get; private set; }

    [JsonInclude]
    public string? DetectedContentType { get; private set; }

    [JsonInclude]
    public string? OriginalSha256 { get; private set; }

    [JsonInclude]
    public FileExtractedMetadata? ExtractedMetadata { get; private set; }

    // Safe redacted public failure projection
    [JsonInclude]
    public FilePublicFailureCode? PublicFailureCode { get; private set; }

    [JsonInclude]
    public string? PublicFailureReason { get; private set; }

    // Internal / sensitive security & storage metadata — NEVER exposed to Public API callers
    [JsonInclude]
    public FileScanVerdict ScanVerdict { get; private set; } = FileScanVerdict.Pending;

    [JsonInclude]
    public string? ScannedETag { get; private set; }

    [JsonInclude]
    public string? DefenderCorrelationId { get; private set; }

    [JsonInclude]
    public IReadOnlyList<string>? MalwareNamesFound { get; private set; }

    [JsonInclude]
    public string? InternalFailureDetail { get; private set; }

    [JsonInclude]
    public string? LandingBlobName { get; private set; }

    [JsonInclude]
    public string? PayloadContentBlobName { get; private set; }

    [JsonInclude]
    public string? QuarantineBlobName { get; private set; }

    [JsonInclude]
    public string? ProcessedBlobName { get; private set; }

    [JsonIgnore]
    public bool IsTerminal => Status is
        SubmissionFileStatus.Expired or
        SubmissionFileStatus.Promoted or
        SubmissionFileStatus.Unsafe or
        SubmissionFileStatus.Invalid or
        SubmissionFileStatus.ScanFailed or
        SubmissionFileStatus.Deleted;

    public static SubmissionFileEnvelope Create(
        Guid submissionId,
        string ownerOrgKey,
        string originalFileName,
        string sanitisedFileName,
        string extension,
        string declaredContentType,
        long declaredSizeBytes,
        DateTimeOffset createdAtUtc,
        DateTimeOffset uploadExpiresAtUtc,
        string landingBlobName,
        Guid? fileId = null,
        Guid? initExecutionId = null,
        string? uploadedByActorId = null,
        string? correlationId = null,
        string? category = null,
        IReadOnlyDictionary<string, string>? clientMetadata = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(submissionId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerOrgKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(sanitisedFileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);
        ArgumentException.ThrowIfNullOrWhiteSpace(declaredContentType);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(declaredSizeBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(landingBlobName);

        var resolvedFileId = fileId.HasValue && fileId.Value != Guid.Empty
            ? fileId.Value
            : Guid.CreateVersion7();

        return new SubmissionFileEnvelope
        {
            EnvelopeVersion = 1,
            FileId = resolvedFileId,
            SubmissionId = submissionId,
            InitExecutionId = initExecutionId is { } id && id != Guid.Empty ? id : null,
            OwnerOrgKey = ownerOrgKey.Trim(),
            UploadedByActorId = string.IsNullOrWhiteSpace(uploadedByActorId) ? null : uploadedByActorId.Trim(),
            CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? null : correlationId.Trim(),
            OriginalFileName = originalFileName,
            SanitisedFileName = sanitisedFileName,
            Extension = extension.Trim().ToLowerInvariant(),
            DeclaredContentType = declaredContentType.Trim(),
            DeclaredSizeBytes = declaredSizeBytes,
            Category = string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
            ClientMetadata = clientMetadata is { Count: > 0 }
                ? new Dictionary<string, string>(clientMetadata, StringComparer.Ordinal)
                : null,
            Status = SubmissionFileStatus.AwaitingUpload,
            BinaryState = FileBinaryState.None,
            CreatedAtUtc = createdAtUtc,
            UploadExpiresAtUtc = uploadExpiresAtUtc,
            UpdatedAtUtc = createdAtUtc,
            ScanVerdict = FileScanVerdict.Pending,
            LandingBlobName = landingBlobName
        };
    }

    /// <summary>
    /// Computes the effective status at <paramref name="utcNow"/>, lazily surfacing
    /// <see cref="SubmissionFileStatus.Expired"/> once the upload window has elapsed without an upload.
    /// </summary>
    public SubmissionFileStatus GetEffectiveStatus(DateTimeOffset utcNow)
    {
        if (Status == SubmissionFileStatus.AwaitingUpload && utcNow > UploadExpiresAtUtc)
        {
            return SubmissionFileStatus.Expired;
        }

        return Status;
    }

    public bool IsInFlight(DateTimeOffset utcNow)
    {
        var effective = GetEffectiveStatus(utcNow);
        return effective is
            SubmissionFileStatus.AwaitingUpload or
            SubmissionFileStatus.Scanning or
            SubmissionFileStatus.PostProcessing;
    }

    public bool IsScanStale(DateTimeOffset utcNow, int scanTimeoutMinutes)
    {
        if (Status != SubmissionFileStatus.Scanning)
        {
            return false;
        }

        var baseline = UploadedAtUtc ?? CreatedAtUtc;
        var timeout = Math.Max(1, scanTimeoutMinutes);
        return utcNow > baseline.AddMinutes(timeout);
    }

    public (FileTransactionState State, FileTransactionStage Stage) GetTransactionProjection(DateTimeOffset utcNow)
    {
        var effective = GetEffectiveStatus(utcNow);
        return effective switch
        {
            SubmissionFileStatus.AwaitingUpload => (FileTransactionState.Pending, FileTransactionStage.AwaitingUpload),
            SubmissionFileStatus.Scanning => (FileTransactionState.InProgress, FileTransactionStage.Scanning),
            SubmissionFileStatus.PostProcessing => (FileTransactionState.InProgress, FileTransactionStage.PostProcessing),
            SubmissionFileStatus.Ready or SubmissionFileStatus.Promoted => (FileTransactionState.Succeeded, FileTransactionStage.Completed),
            SubmissionFileStatus.Expired => (FileTransactionState.Failed, FileTransactionStage.Expired),
            SubmissionFileStatus.Unsafe or SubmissionFileStatus.Invalid or SubmissionFileStatus.ScanFailed =>
                (FileTransactionState.Failed, FileTransactionStage.Rejected),
            SubmissionFileStatus.Deleted => (FileTransactionState.Cancelled, FileTransactionStage.Deleted),
            _ => (FileTransactionState.Failed, FileTransactionStage.Rejected)
        };
    }

    public long EffectiveSizeBytes => ActualSizeBytes ?? DeclaredSizeBytes;

    public bool MarkScanning(DateTimeOffset uploadedAtUtc)
    {
        if (Status != SubmissionFileStatus.AwaitingUpload)
        {
            return false;
        }

        Status = SubmissionFileStatus.Scanning;
        BinaryState = FileBinaryState.Landing;
        UploadedAtUtc = uploadedAtUtc;
        UpdatedAtUtc = uploadedAtUtc;
        return true;
    }

    public bool MarkExpired(DateTimeOffset utcNow)
    {
        if (Status != SubmissionFileStatus.AwaitingUpload)
        {
            return false;
        }

        Status = SubmissionFileStatus.Expired;
        BinaryState = FileBinaryState.None;
        PublicFailureCode = FilePublicFailureCode.UploadExpired;
        PublicFailureReason = FileMessages.GenericUploadExpiredReason;
        UpdatedAtUtc = utcNow;
        return true;
    }

    public void MarkPostProcessing(
        DateTimeOffset scanCompletedAtUtc,
        string? scannedETag,
        string? defenderCorrelationId)
    {
        Status = SubmissionFileStatus.PostProcessing;
        ScanVerdict = FileScanVerdict.Clean;
        ScanCompletedAtUtc = scanCompletedAtUtc;
        ScannedETag = scannedETag;
        DefenderCorrelationId = defenderCorrelationId;
        UpdatedAtUtc = scanCompletedAtUtc;
    }

    public void MarkReady(
        DateTimeOffset readyAtUtc,
        long actualSizeBytes,
        string detectedContentType,
        string sha256,
        string payloadContentBlobName,
        FileExtractedMetadata? extractedMetadata = null)
    {
        Status = SubmissionFileStatus.Ready;
        BinaryState = FileBinaryState.CoreDraft;
        ActualSizeBytes = actualSizeBytes;
        DetectedContentType = detectedContentType;
        OriginalSha256 = sha256;
        PayloadContentBlobName = payloadContentBlobName;
        ExtractedMetadata = extractedMetadata;
        ReadyAtUtc = readyAtUtc;
        PublicFailureCode = null;
        PublicFailureReason = null;
        UpdatedAtUtc = readyAtUtc;
    }

    public void MarkPromoted(DateTimeOffset promotedAtUtc, string processedBlobName)
    {
        Status = SubmissionFileStatus.Promoted;
        BinaryState = FileBinaryState.Promoted;
        ProcessedBlobName = processedBlobName;
        PromotedAtUtc = promotedAtUtc;
        UpdatedAtUtc = promotedAtUtc;
    }

    public void MarkUnsafe(
        DateTimeOffset scanCompletedAtUtc,
        string? scannedETag,
        string? defenderCorrelationId,
        IReadOnlyList<string>? malwareNamesFound,
        string? quarantineBlobName,
        DateTimeOffset? binaryDeletedAtUtc)
    {
        Status = SubmissionFileStatus.Unsafe;
        ScanVerdict = FileScanVerdict.Malicious;
        ScanCompletedAtUtc = scanCompletedAtUtc;
        ScannedETag = scannedETag;
        DefenderCorrelationId = defenderCorrelationId;
        MalwareNamesFound = malwareNamesFound is { Count: > 0 } ? malwareNamesFound.ToArray() : null;
        QuarantineBlobName = string.IsNullOrWhiteSpace(quarantineBlobName) ? null : quarantineBlobName;
        BinaryDeletedAtUtc = binaryDeletedAtUtc ?? scanCompletedAtUtc;
        BinaryState = !string.IsNullOrWhiteSpace(quarantineBlobName)
            ? FileBinaryState.QuarantinedAndDeletedFromLanding
            : FileBinaryState.Deleted;
        PublicFailureCode = FilePublicFailureCode.FileRejectedUnsafe;
        PublicFailureReason = FileMessages.GenericUnsafeFailureReason;
        UpdatedAtUtc = scanCompletedAtUtc;
    }

    public void MarkInvalid(
        DateTimeOffset utcNow,
        FilePublicFailureCode failureCode,
        string publicFailureReason,
        string? internalFailureDetail,
        DateTimeOffset? binaryDeletedAtUtc)
    {
        Status = SubmissionFileStatus.Invalid;
        BinaryState = FileBinaryState.Deleted;
        BinaryDeletedAtUtc = binaryDeletedAtUtc ?? utcNow;
        PublicFailureCode = failureCode;
        PublicFailureReason = string.IsNullOrWhiteSpace(publicFailureReason)
            ? FileMessages.GenericInvalidFailureReason
            : publicFailureReason;
        InternalFailureDetail = internalFailureDetail;
        UpdatedAtUtc = utcNow;
    }

    public void MarkScanFailed(
        DateTimeOffset utcNow,
        FileScanVerdict verdict,
        string? defenderCorrelationId,
        string? internalFailureDetail,
        DateTimeOffset? binaryDeletedAtUtc)
    {
        Status = SubmissionFileStatus.ScanFailed;
        ScanVerdict = verdict;
        ScanCompletedAtUtc = utcNow;
        DefenderCorrelationId = defenderCorrelationId;
        InternalFailureDetail = internalFailureDetail;
        BinaryState = FileBinaryState.Deleted;
        BinaryDeletedAtUtc = binaryDeletedAtUtc ?? utcNow;
        PublicFailureCode = FilePublicFailureCode.SecurityScanFailed;
        PublicFailureReason = FileMessages.GenericScanFailedReason;
        UpdatedAtUtc = utcNow;
    }

    public void MarkDeleted(DateTimeOffset deletedAtUtc, bool binaryDeleted)
    {
        Status = SubmissionFileStatus.Deleted;
        DeletedAtUtc = deletedAtUtc;
        if (binaryDeleted)
        {
            BinaryDeletedAtUtc ??= deletedAtUtc;
            if (BinaryState != FileBinaryState.QuarantinedAndDeletedFromLanding)
            {
                BinaryState = FileBinaryState.Deleted;
            }
        }
        else if (BinaryState == FileBinaryState.None)
        {
            BinaryState = FileBinaryState.None;
        }

        UpdatedAtUtc = deletedAtUtc;
    }
}
