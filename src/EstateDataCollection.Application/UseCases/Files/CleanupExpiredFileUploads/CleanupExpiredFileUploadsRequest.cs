namespace EstateDataCollection.Application.UseCases.Files.CleanupExpiredFileUploads;

public sealed record CleanupExpiredFileUploadsRequest(
    int MaxItems = 250,
    bool DryRun = false);
