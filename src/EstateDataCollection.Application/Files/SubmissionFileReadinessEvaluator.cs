using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Files;

/// <summary>
/// Evaluates file attachment readiness, summary counts, lazy <see cref="SubmissionFileStatus.Expired"/> and
/// stale-scan diagnostics across <c>GET /submissions/{id}</c>, <c>GET /submissions/{id}/check</c>, and
/// <c>POST /submissions/{id}/finalise</c>.
/// </summary>
public sealed class SubmissionFileReadinessEvaluator(
    ISubmissionFileStore fileStore,
    IOptions<FileManagementOptions> options
) : ISubmissionFileReadinessEvaluator
{
    private readonly FileManagementOptions _options =
        (options ?? throw new ArgumentNullException(nameof(options))).Value;

    public async Task<Result<SubmissionFileReadinessReport>> EvaluateAsync(
        SubmissionSession session,
        SchemaMetadata? schemaMetadata,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        var schemaPolicy = schemaMetadata?.FilePolicy;

        if (session.IsFinalised)
        {
            if (!string.IsNullOrWhiteSpace(session.ProcessedBundlePrefix))
            {
                var manifestResult = await fileStore.ReadManifestAsync(session.ProcessedBundlePrefix, cancellationToken);
                if (manifestResult.IsSuccess && manifestResult.Value is not null)
                {
                    return EvaluateFinalisedManifest(manifestResult.Value, schemaPolicy);
                }
            }

            // Fallback to reading stored envelopes if manifest was not written (e.g. legacy finalised submission).
            var finalisedEnvelopes = await fileStore.ListEnvelopesAsync(session.SubmissionId, cancellationToken);
            if (finalisedEnvelopes.IsFailure)
            {
                return finalisedEnvelopes.Error;
            }

            return EvaluateEnvelopes(
                session.SubmissionId,
                finalisedEnvelopes.Value.Select(r => r.Envelope).ToArray(),
                schemaPolicy,
                DateTimeOffset.UtcNow);
        }

        var listResult = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.FileReadinessEvaluation,
            () => fileStore.ListEnvelopesAsync(session.SubmissionId, cancellationToken),
            records => new ProcessStepDetails(
                ItemCount: records.Count,
                Summary: $"Evaluated {records.Count} file envelope(s) for submission readiness."));

        if (listResult.IsFailure)
        {
            return listResult.Error;
        }

        return EvaluateEnvelopes(
            session.SubmissionId,
            listResult.Value.Select(r => r.Envelope).ToArray(),
            schemaPolicy,
            DateTimeOffset.UtcNow);
    }

    public SubmissionFileReadinessReport EvaluateEnvelopes(
        Guid submissionId,
        IReadOnlyList<SubmissionFileEnvelope> envelopes,
        SchemaFilePolicy? schemaFilePolicy,
        DateTimeOffset utcNow)
    {
        var effectivePolicy = _options.ResolveEffectivePolicy(schemaFilePolicy);
        var list = envelopes ?? [];

        var readyCount = 0;
        var promotedCount = 0;
        var awaitingUploadCount = 0;
        var scanningCount = 0;
        var postProcessingCount = 0;
        var unsafeCount = 0;
        var invalidCount = 0;
        var scanFailedCount = 0;
        var expiredCount = 0;
        var deletedCount = 0;
        var staleScanCount = 0;
        long totalReadyBytes = 0;

        foreach (var envelope in list)
        {
            var status = envelope.GetEffectiveStatus(utcNow);
            switch (status)
            {
                case SubmissionFileStatus.Ready:
                    readyCount++;
                    totalReadyBytes += envelope.EffectiveSizeBytes;
                    break;
                case SubmissionFileStatus.Promoted:
                    promotedCount++;
                    totalReadyBytes += envelope.EffectiveSizeBytes;
                    break;
                case SubmissionFileStatus.AwaitingUpload:
                    awaitingUploadCount++;
                    break;
                case SubmissionFileStatus.Scanning:
                    scanningCount++;
                    if (envelope.IsScanStale(utcNow, _options.ScanTimeoutMinutes))
                    {
                        staleScanCount++;
                    }

                    break;
                case SubmissionFileStatus.PostProcessing:
                    postProcessingCount++;
                    break;
                case SubmissionFileStatus.Unsafe:
                    unsafeCount++;
                    break;
                case SubmissionFileStatus.Invalid:
                    invalidCount++;
                    break;
                case SubmissionFileStatus.ScanFailed:
                    scanFailedCount++;
                    break;
                case SubmissionFileStatus.Expired:
                    expiredCount++;
                    break;
                case SubmissionFileStatus.Deleted:
                    deletedCount++;
                    break;
            }
        }

        var pendingCount = awaitingUploadCount + scanningCount + postProcessingCount;
        var hasBlockingPending = _options.BlockOnPendingFiles && pendingCount > 0;

        var blockingUnsafe = effectivePolicy.UnsafeFileFinalisationPolicy == RejectedFileFinalisationPolicy.BlockUntilDismissed
            ? unsafeCount
            : 0;
        var blockingInvalid = effectivePolicy.InvalidFileFinalisationPolicy == RejectedFileFinalisationPolicy.BlockUntilDismissed
            ? invalidCount
            : 0;
        // ScanFailed always blocks until dismissed or retried if pending/unresolved — treat under invalid policy floor.
        var blockingScanFailed = effectivePolicy.InvalidFileFinalisationPolicy == RejectedFileFinalisationPolicy.BlockUntilDismissed
            ? scanFailedCount
            : 0;

        var totalBlockingRejected = blockingUnsafe + blockingInvalid + blockingScanFailed;
        var hasBlockingRejected = totalBlockingRejected > 0;

        var blockingErrors = new List<ValidationError>();
        var nextSteps = new List<string>();
        var filesUrl = AppRoutes.PublicApi.SubmissionFiles(submissionId);

        if (hasBlockingPending)
        {
            blockingErrors.Add(new ValidationError(
                "$.files",
                ErrorMessages.SubmissionFilesStillProcessing,
                RuleId: "FILES-PENDING",
                Severity: RuleSeverity.Error,
                EngineId: SubmissionProcessCatalog.FileReadinessEvaluation.Engine));

            nextSteps.Add(FileMessages.FilePendingScanNextStep(pendingCount, filesUrl));
        }

        if (staleScanCount > 0)
        {
            nextSteps.Add(FileMessages.FileStaleScanNextStep(staleScanCount, filesUrl));
        }

        if (hasBlockingRejected)
        {
            blockingErrors.Add(new ValidationError(
                "$.files",
                ErrorMessages.SubmissionUnsafeOrInvalidFilesPresent,
                RuleId: "FILES-REJECTED",
                Severity: RuleSeverity.Error,
                EngineId: SubmissionProcessCatalog.FileReadinessEvaluation.Engine));

            nextSteps.Add(FileMessages.FileRejectedBlocksFinalisationNextStep(totalBlockingRejected, filesUrl));
        }

        // Category minFiles / required check when schema defines categories.
        if (effectivePolicy.Categories is { Count: > 0 })
        {
            foreach (var category in effectivePolicy.Categories)
            {
                var minRequired = category.MinFiles ?? (category.Required ? 1 : 0);
                if (minRequired <= 0)
                {
                    continue;
                }

                var activeReadyInCategory = list.Count(e =>
                    string.Equals(e.Category, category.Name, StringComparison.OrdinalIgnoreCase) &&
                    e.GetEffectiveStatus(utcNow) is SubmissionFileStatus.Ready or SubmissionFileStatus.Promoted);

                if (activeReadyInCategory < minRequired)
                {
                    blockingErrors.Add(new ValidationError(
                        $"$.files.{category.Name}",
                        $"Category '{category.Name}' requires at least {minRequired} Ready file attachment(s) (currently {activeReadyInCategory}).",
                        RuleId: "FILES-CATEGORY-REQUIRED",
                        Severity: RuleSeverity.Error,
                        EngineId: SubmissionProcessCatalog.FileReadinessEvaluation.Engine));
                }
            }
        }

        Error? finalisationBlockingError = null;
        if (hasBlockingPending)
        {
            finalisationBlockingError = Error.Conflict(ErrorCodes.SubmissionFilesStillProcessing);
        }
        else if (hasBlockingRejected || blockingErrors.Count > 0)
        {
            finalisationBlockingError = Error.Validation(
                ErrorCodes.SubmissionUnsafeOrInvalidFilesPresent,
                errors: blockingErrors);
        }

        var isReadyForFinalisation = !hasBlockingPending && !hasBlockingRejected && blockingErrors.Count == 0;

        var summary = new SubmissionFilesSummaryDto(
            FilesEnabled: effectivePolicy.Enabled,
            TotalEnvelopes: list.Count,
            ReadyCount: readyCount,
            PromotedCount: promotedCount,
            PendingCount: pendingCount,
            AwaitingUploadCount: awaitingUploadCount,
            ScanningCount: scanningCount,
            PostProcessingCount: postProcessingCount,
            UnsafeCount: unsafeCount,
            InvalidCount: invalidCount,
            ScanFailedCount: scanFailedCount,
            ExpiredCount: expiredCount,
            DeletedCount: deletedCount,
            StaleScanCount: staleScanCount,
            TotalReadyBytes: totalReadyBytes,
            IsReadyForFinalisation: isReadyForFinalisation,
            HasBlockingPendingFiles: hasBlockingPending,
            HasBlockingRejectedFiles: hasBlockingRejected);

        return new SubmissionFileReadinessReport(
            Summary: summary,
            BlockingErrors: blockingErrors,
            RecommendedNextSteps: nextSteps,
            FinalisationBlockingError: finalisationBlockingError);
    }

    public SubmissionFileReadinessReport EvaluateFinalisedManifest(
        SubmissionFileManifest? manifest,
        SchemaFilePolicy? schemaFilePolicy)
    {
        var effectivePolicy = _options.ResolveEffectivePolicy(schemaFilePolicy);
        if (manifest is null)
        {
            return new SubmissionFileReadinessReport(
                Summary: SubmissionFilesSummaryDto.Empty(effectivePolicy.Enabled),
                BlockingErrors: [],
                RecommendedNextSteps: [],
                FinalisationBlockingError: null);
        }

        var promotedCount = manifest.Files.Count;
        var totalReadyBytes = manifest.Files.Sum(f => f.ActualSizeBytes);
        var unsafeCount = manifest.RejectedFiles.Count(f => f.Status == SubmissionFileStatus.Unsafe);
        var invalidCount = manifest.RejectedFiles.Count(f => f.Status == SubmissionFileStatus.Invalid);
        var scanFailedCount = manifest.RejectedFiles.Count(f => f.Status == SubmissionFileStatus.ScanFailed);
        var expiredCount = manifest.RejectedFiles.Count(f => f.Status == SubmissionFileStatus.Expired);
        var deletedCount = manifest.RejectedFiles.Count(f => f.Status == SubmissionFileStatus.Deleted);

        var summary = new SubmissionFilesSummaryDto(
            FilesEnabled: effectivePolicy.Enabled || promotedCount > 0 || manifest.RejectedFiles.Count > 0,
            TotalEnvelopes: promotedCount + manifest.RejectedFiles.Count,
            ReadyCount: 0,
            PromotedCount: promotedCount,
            PendingCount: 0,
            AwaitingUploadCount: 0,
            ScanningCount: 0,
            PostProcessingCount: 0,
            UnsafeCount: unsafeCount,
            InvalidCount: invalidCount,
            ScanFailedCount: scanFailedCount,
            ExpiredCount: expiredCount,
            DeletedCount: deletedCount,
            StaleScanCount: 0,
            TotalReadyBytes: totalReadyBytes,
            IsReadyForFinalisation: true,
            HasBlockingPendingFiles: false,
            HasBlockingRejectedFiles: false);

        return new SubmissionFileReadinessReport(
            Summary: summary,
            BlockingErrors: [],
            RecommendedNextSteps: [],
            FinalisationBlockingError: null);
    }
}
