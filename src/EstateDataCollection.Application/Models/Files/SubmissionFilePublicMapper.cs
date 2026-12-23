using System.Security.Cryptography;
using System.Text;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Models.Files;

/// <summary>
/// Redacted Public DTO mapper and RFC 9110 weak/strong ETag utilities for submission files.
/// </summary>
public static class SubmissionFilePublicMapper
{
    public static SubmissionFilePublicDto FromEnvelope(
        SubmissionFileEnvelope envelope,
        DateTimeOffset utcNow,
        int scanTimeoutMinutes)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var effectiveStatus = envelope.GetEffectiveStatus(utcNow);
        var isScanStale = envelope.IsScanStale(utcNow, scanTimeoutMinutes);
        var (txState, txStage) = envelope.GetTransactionProjection(utcNow);

        FilePublicFailureCode? failureCode = envelope.PublicFailureCode;
        string? failureReason = envelope.PublicFailureReason;

        if (effectiveStatus == SubmissionFileStatus.Expired && failureCode is null)
        {
            failureCode = FilePublicFailureCode.UploadExpired;
            failureReason ??= FileMessages.GenericUploadExpiredReason;
        }
        else if (effectiveStatus == SubmissionFileStatus.Unsafe)
        {
            failureCode ??= FilePublicFailureCode.FileRejectedUnsafe;
            failureReason = FileMessages.GenericUnsafeFailureReason;
        }
        else if (effectiveStatus == SubmissionFileStatus.Invalid)
        {
            failureCode ??= FilePublicFailureCode.FileRejectedInvalidType;
            failureReason ??= FileMessages.GenericInvalidFailureReason;
        }
        else if (effectiveStatus == SubmissionFileStatus.ScanFailed)
        {
            failureCode ??= FilePublicFailureCode.SecurityScanFailed;
            failureReason ??= FileMessages.GenericScanFailedReason;
        }

        DateTimeOffset? uploadExpiresAtUtc = effectiveStatus is SubmissionFileStatus.AwaitingUpload or SubmissionFileStatus.Expired
            ? envelope.UploadExpiresAtUtc
            : null;

        return new SubmissionFilePublicDto(
            FileId: envelope.FileId,
            SubmissionId: envelope.SubmissionId,
            FileName: envelope.SanitisedFileName,
            Extension: envelope.Extension,
            DeclaredContentType: envelope.DeclaredContentType,
            DetectedContentType: envelope.DetectedContentType,
            DeclaredSizeBytes: envelope.DeclaredSizeBytes,
            ActualSizeBytes: envelope.ActualSizeBytes,
            Sha256: envelope.OriginalSha256,
            Category: envelope.Category,
            ClientMetadata: envelope.ClientMetadata,
            ExtractedMetadata: envelope.ExtractedMetadata,
            Status: effectiveStatus.ToNode(),
            Transaction: new SubmissionFileTransactionDto(txState.ToNode(), txStage.ToNode(), isScanStale),
            IsScanStale: isScanStale,
            FailureCode: failureCode.HasValue && failureCode.Value != FilePublicFailureCode.None
                ? failureCode.Value.ToNode()
                : null,
            FailureReason: failureReason,
            CreatedAtUtc: envelope.CreatedAtUtc,
            UploadExpiresAtUtc: uploadExpiresAtUtc,
            UploadedAtUtc: envelope.UploadedAtUtc,
            ReadyAtUtc: envelope.ReadyAtUtc,
            PromotedAtUtc: envelope.PromotedAtUtc,
            DeletedAtUtc: envelope.DeletedAtUtc,
            UpdatedAtUtc: envelope.UpdatedAtUtc,
            StatusUrl: AppRoutes.PublicApi.SubmissionFileDetail(envelope.SubmissionId, envelope.FileId));
    }

    public static SubmissionFilePublicDto FromPromotedEntry(
        Guid submissionId,
        PromotedSubmissionFileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return new SubmissionFilePublicDto(
            FileId: entry.FileId,
            SubmissionId: submissionId,
            FileName: entry.FileName,
            Extension: entry.Extension,
            DeclaredContentType: entry.ContentType,
            DetectedContentType: entry.ContentType,
            DeclaredSizeBytes: entry.ActualSizeBytes,
            ActualSizeBytes: entry.ActualSizeBytes,
            Sha256: entry.Sha256,
            Category: entry.Category,
            ClientMetadata: entry.ClientMetadata,
            ExtractedMetadata: entry.ExtractedMetadata,
            Status: SubmissionFileStatus.Promoted.ToNode(),
            Transaction: new SubmissionFileTransactionDto(
                FileTransactionState.Succeeded.ToNode(),
                FileTransactionStage.Completed.ToNode(),
                IsScanStale: false),
            IsScanStale: false,
            FailureCode: null,
            FailureReason: null,
            CreatedAtUtc: entry.CreatedAtUtc,
            UploadExpiresAtUtc: null,
            UploadedAtUtc: null,
            ReadyAtUtc: entry.ReadyAtUtc,
            PromotedAtUtc: entry.PromotedAtUtc,
            DeletedAtUtc: null,
            UpdatedAtUtc: entry.PromotedAtUtc,
            StatusUrl: AppRoutes.PublicApi.SubmissionFileDetail(submissionId, entry.FileId));
    }

    public static SubmissionFilePublicDto FromRejectedEntry(
        Guid submissionId,
        RedactedRejectedFileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var extension = Path.GetExtension(entry.FileName).ToLowerInvariant();
        var stage = entry.Status switch
        {
            SubmissionFileStatus.Expired => FileTransactionStage.Expired,
            SubmissionFileStatus.Deleted => FileTransactionStage.Deleted,
            _ => FileTransactionStage.Rejected
        };
        var txState = entry.Status == SubmissionFileStatus.Deleted
            ? FileTransactionState.Cancelled
            : FileTransactionState.Failed;

        return new SubmissionFilePublicDto(
            FileId: entry.FileId,
            SubmissionId: submissionId,
            FileName: entry.FileName,
            Extension: extension,
            DeclaredContentType: string.Empty,
            DetectedContentType: null,
            DeclaredSizeBytes: 0,
            ActualSizeBytes: null,
            Sha256: null,
            Category: entry.Category,
            ClientMetadata: null,
            ExtractedMetadata: null,
            Status: entry.Status.ToNode(),
            Transaction: new SubmissionFileTransactionDto(txState.ToNode(), stage.ToNode(), IsScanStale: false),
            IsScanStale: false,
            FailureCode: entry.FailureCode.HasValue && entry.FailureCode.Value != FilePublicFailureCode.None
                ? entry.FailureCode.Value.ToNode()
                : null,
            FailureReason: entry.FailureReason,
            CreatedAtUtc: entry.CreatedAtUtc,
            UploadExpiresAtUtc: null,
            UploadedAtUtc: null,
            ReadyAtUtc: null,
            PromotedAtUtc: null,
            DeletedAtUtc: entry.Status == SubmissionFileStatus.Deleted ? entry.BinaryDeletedAtUtc : null,
            UpdatedAtUtc: entry.BinaryDeletedAtUtc ?? entry.CreatedAtUtc,
            StatusUrl: AppRoutes.PublicApi.SubmissionFileDetail(submissionId, entry.FileId));
    }

    public static string ComputeWeakListETag(
        Guid submissionId,
        IEnumerable<(Guid FileId, SubmissionFileStatus EffectiveStatus, string? RecordETag, DateTimeOffset UpdatedAtUtc, bool IsScanStale)> items)
    {
        var sb = new StringBuilder();
        sb.Append(submissionId);
        foreach (var item in items.OrderBy(i => i.FileId))
        {
            sb.Append('|')
              .Append(item.FileId)
              .Append(':')
              .Append((int)item.EffectiveStatus)
              .Append(':')
              .Append(item.RecordETag ?? item.UpdatedAtUtc.UtcTicks.ToString())
              .Append(':')
              .Append(item.IsScanStale ? '1' : '0');
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        var token = Convert.ToHexString(hash[..12]).ToLowerInvariant();
        return $"W/\"files-{token}\"";
    }

    public static string FormatItemETag(
        string? nativeETag,
        SubmissionFileEnvelope envelope,
        SubmissionFileStatus effectiveStatus,
        bool isScanStale)
    {
        var baseTag = !string.IsNullOrWhiteSpace(nativeETag)
            ? nativeETag.Trim().Trim('"')
            : $"{envelope.FileId:N}-{envelope.UpdatedAtUtc.UtcTicks}";

        var suffix = string.Empty;
        if (effectiveStatus != envelope.Status)
        {
            suffix += $"-{effectiveStatus}";
        }

        if (isScanStale)
        {
            suffix += "-stale";
        }

        if (string.IsNullOrEmpty(suffix) && !string.IsNullOrWhiteSpace(nativeETag))
        {
            return nativeETag.Trim().StartsWith('"') || nativeETag.Trim().StartsWith("W/\"", StringComparison.Ordinal)
                ? nativeETag.Trim()
                : $"\"{baseTag}\"";
        }

        return $"W/\"{baseTag}{suffix}\"";
    }

    /// <summary>
    /// RFC 9110 weak ETag comparison supporting <c>*</c> and comma-separated <c>If-None-Match</c> lists.
    /// </summary>
    public static bool ETagMatches(string? ifNoneMatchHeader, string? currentETag)
    {
        if (string.IsNullOrWhiteSpace(ifNoneMatchHeader) || string.IsNullOrWhiteSpace(currentETag))
        {
            return false;
        }

        var normalizedCurrent = StripWeakAndQuotes(currentETag);
        foreach (var rawCandidate in ifNoneMatchHeader.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = rawCandidate.Trim();
            if (candidate == "*")
            {
                return true;
            }

            if (string.Equals(StripWeakAndQuotes(candidate), normalizedCurrent, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string StripWeakAndQuotes(string etag)
    {
        var trimmed = etag.Trim();
        if (trimmed.StartsWith("W/", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..].Trim();
        }

        return trimmed.Trim('"');
    }
}
