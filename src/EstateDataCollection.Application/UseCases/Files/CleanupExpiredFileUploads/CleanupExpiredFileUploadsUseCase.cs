using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Workflow;

namespace EstateDataCollection.Application.UseCases.Files.CleanupExpiredFileUploads;

/// <summary>
/// Sweeps overdue <see cref="WorkflowBookmarkStatus.Suspended"/> bookmarks on
/// <see cref="PipelineNames.FileUploadPreflight"/>, transitions expired <see cref="SubmissionFileStatus.AwaitingUpload"/>
/// envelopes to <see cref="SubmissionFileStatus.Expired"/> under ETag concurrency, marks bookmarks
/// <see cref="WorkflowBookmarkStatus.TimedOut"/>, and removes any orphaned Landing blobs when Landing Storage is wired.
/// </summary>
public sealed class CleanupExpiredFileUploadsUseCase(
    IWorkflowBookmarkStore bookmarkStore,
    ISubmissionFileStore fileStore,
    ILandingBlobStore landingBlobStore,
    TimeProvider? timeProvider = null
) : IUseCase<CleanupExpiredFileUploadsResult, CleanupExpiredFileUploadsRequest>
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<Result<CleanupExpiredFileUploadsResult>> ExecuteAsync(
        CleanupExpiredFileUploadsRequest request,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var maxItems = Math.Clamp(request.MaxItems, 1, 2_000);

        var listResult = await bookmarkStore.ListAsync(
            pipelineName: PipelineNames.FileUploadPreflight,
            status: WorkflowBookmarkStatus.Suspended,
            cancellationToken: cancellationToken);

        if (listResult.IsFailure)
        {
            return listResult.Error;
        }

        var bookmarksInspected = 0;
        var bookmarksTimedOut = 0;
        var envelopesExpired = 0;
        var landingBlobsDeleted = 0;
        var errorsEncountered = 0;

        foreach (var bookmark in listResult.Value)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (bookmarksInspected >= maxItems)
            {
                break;
            }

            bookmarksInspected++;
            if (!bookmark.IsExpiredAt(now))
            {
                continue;
            }

            Guid? submissionId = TryReadGuid(bookmark.EntityRef, "submissionId");
            Guid? fileId = TryReadGuid(bookmark.EntityRef, "fileId");

            if (submissionId.HasValue && fileId.HasValue)
            {
                var envResult = await fileStore.GetEnvelopeAsync(submissionId.Value, fileId.Value, cancellationToken);
                if (envResult.IsFailure)
                {
                    errorsEncountered++;
                    continue;
                }

                if (envResult.Value is { } envRecord)
                {
                    var envelope = envRecord.Envelope;
                    if (envelope.Status == SubmissionFileStatus.AwaitingUpload && now >= envelope.UploadExpiresAtUtc)
                    {
                        if (!request.DryRun)
                        {
                            if (!string.IsNullOrWhiteSpace(envelope.LandingBlobName))
                            {
                                var delRes = await landingBlobStore.DeleteLandingBlobAsync(envelope.LandingBlobName, cancellationToken);
                                if (delRes.IsSuccess && delRes.Value)
                                {
                                    landingBlobsDeleted++;
                                }
                            }

                            if (envelope.MarkExpired(now))
                            {
                                var saveEnv = await fileStore.SaveEnvelopeAsync(envelope, envRecord.ETag, cancellationToken);
                                if (saveEnv.IsSuccess)
                                {
                                    envelopesExpired++;
                                }
                                else if (saveEnv.Error.Type != ErrorType.Conflict)
                                {
                                    errorsEncountered++;
                                }
                            }
                        }
                        else
                        {
                            envelopesExpired++;
                        }
                    }
                }
            }

            if (request.DryRun)
            {
                bookmarksTimedOut++;
                continue;
            }

            var currentBookmark = await bookmarkStore.GetAsync(
                bookmark.PipelineName,
                bookmark.CorrelationKey,
                cancellationToken);

            if (currentBookmark.IsSuccess &&
                currentBookmark.Value is { Bookmark.Status: WorkflowBookmarkStatus.Suspended } record)
            {
                var timedOut = record.Bookmark.MarkTimedOut(
                    now,
                    failureSummary: "Upload or Defender scan window elapsed without completion.");

                var saveBookmark = await bookmarkStore.SaveAsync(timedOut, record.ETag, cancellationToken);
                if (saveBookmark.IsSuccess)
                {
                    bookmarksTimedOut++;
                }
                else if (saveBookmark.Error.Type != ErrorType.Conflict)
                {
                    errorsEncountered++;
                }
            }
        }

        return new CleanupExpiredFileUploadsResult(
            EvaluatedAtUtc: now,
            DryRun: request.DryRun,
            BookmarksInspected: bookmarksInspected,
            BookmarksTimedOut: bookmarksTimedOut,
            EnvelopesExpired: envelopesExpired,
            LandingBlobsDeleted: landingBlobsDeleted,
            ErrorsEncountered: errorsEncountered);
    }

    private static Guid? TryReadGuid(IReadOnlyDictionary<string, string>? entityRef, string key)
    {
        if (entityRef is not null &&
            entityRef.TryGetValue(key, out var raw) &&
            Guid.TryParse(raw, out var parsed))
        {
            return parsed;
        }

        return null;
    }
}
