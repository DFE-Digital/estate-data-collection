namespace EstateDataCollection.Application.UseCases.Files.CleanupExpiredFileUploads;

public sealed record CleanupExpiredFileUploadsResult(
    DateTimeOffset EvaluatedAtUtc,
    bool DryRun,
    int BookmarksInspected,
    int BookmarksTimedOut,
    int EnvelopesExpired,
    int LandingBlobsDeleted,
    int ErrorsEncountered);
