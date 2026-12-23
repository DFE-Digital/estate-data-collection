namespace EstateDataCollection.Application.Models.Files;

/// <summary>
/// Safe aggregate summary of a submission's file attachments surfaced on <c>GET /submissions/{id}</c>,
/// <c>GET /submissions/{id}/check</c>, and <c>GET /submissions/{id}/files</c>.
/// Contains zero sensitive Defender malware details or internal storage paths.
/// </summary>
public sealed record SubmissionFilesSummaryDto(
    bool FilesEnabled,
    int TotalEnvelopes,
    int ReadyCount,
    int PromotedCount,
    int PendingCount,
    int AwaitingUploadCount,
    int ScanningCount,
    int PostProcessingCount,
    int UnsafeCount,
    int InvalidCount,
    int ScanFailedCount,
    int ExpiredCount,
    int DeletedCount,
    int StaleScanCount,
    long TotalReadyBytes,
    bool IsReadyForFinalisation,
    bool HasBlockingPendingFiles,
    bool HasBlockingRejectedFiles)
{
    public static SubmissionFilesSummaryDto Empty(bool filesEnabled) => new(
        FilesEnabled: filesEnabled,
        TotalEnvelopes: 0,
        ReadyCount: 0,
        PromotedCount: 0,
        PendingCount: 0,
        AwaitingUploadCount: 0,
        ScanningCount: 0,
        PostProcessingCount: 0,
        UnsafeCount: 0,
        InvalidCount: 0,
        ScanFailedCount: 0,
        ExpiredCount: 0,
        DeletedCount: 0,
        StaleScanCount: 0,
        TotalReadyBytes: 0,
        IsReadyForFinalisation: true,
        HasBlockingPendingFiles: false,
        HasBlockingRejectedFiles: false);
}
