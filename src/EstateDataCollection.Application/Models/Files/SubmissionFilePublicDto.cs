using EstateDataCollection.Common;
using EstateDataCollection.Domain.Files;

namespace EstateDataCollection.Application.Models.Files;

/// <summary>
/// Safe asynchronous transaction status projection returned inside <see cref="SubmissionFilePublicDto"/>.
/// </summary>
public sealed record SubmissionFileTransactionDto(
    Node<FileTransactionState> State,
    Node<FileTransactionStage> Stage,
    bool IsScanStale);

/// <summary>
/// Safe, redacted Public API projection of a submission file attachment (ADR 0023, ADR 0024).
/// Strictly omits internal security fields (Defender malware names, quarantine paths, scan verdicts,
/// Defender correlation IDs, internal failure details, and raw blob names).
/// </summary>
public sealed record SubmissionFilePublicDto(
    Guid FileId,
    Guid SubmissionId,
    string FileName,
    string Extension,
    string DeclaredContentType,
    string? DetectedContentType,
    long DeclaredSizeBytes,
    long? ActualSizeBytes,
    string? Sha256,
    string? Category,
    IReadOnlyDictionary<string, string>? ClientMetadata,
    FileExtractedMetadata? ExtractedMetadata,
    Node<SubmissionFileStatus> Status,
    SubmissionFileTransactionDto Transaction,
    bool IsScanStale,
    Node<FilePublicFailureCode>? FailureCode,
    string? FailureReason,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UploadExpiresAtUtc,
    DateTimeOffset? UploadedAtUtc,
    DateTimeOffset? ReadyAtUtc,
    DateTimeOffset? PromotedAtUtc,
    DateTimeOffset? DeletedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string StatusUrl);
