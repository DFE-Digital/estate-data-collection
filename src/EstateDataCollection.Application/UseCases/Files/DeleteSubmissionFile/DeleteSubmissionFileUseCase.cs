using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Files.DeleteSubmissionFile;

/// <summary>
/// Draft-only file deletion / dismissal use case.
/// Transitions the permanent <see cref="SubmissionFileEnvelope"/> to <see cref="SubmissionFileStatus.Deleted"/>
/// under ETag optimistic concurrency, removes ephemeral <c>landing</c> or Core <c>payloads/files/content</c>
/// binaries, cancels any suspended preflight bookmark, and NEVER touches <c>quarantine/</c>, <c>audit/</c>,
/// or <c>organisations/security-flags/</c>.
/// </summary>
public sealed class DeleteSubmissionFileUseCase(
    ISubmissionInfrastructure submissionInfrastructure,
    ISubmissionEvaluationService evaluationService,
    ISubmissionFileStore fileStore,
    ILandingBlobStore landingBlobStore,
    IWorkflowBookmarkStore bookmarkStore,
    IOptions<FileManagementOptions> fileOptions,
    DeleteSubmissionFileUseCaseInstrumentation instrumentation,
    TimeProvider? timeProvider = null
) : IUseCase<DeleteSubmissionFileResult, DeleteSubmissionFileRequest>
{
    private const int MaxConcurrencyAttempts = 3;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<Result<DeleteSubmissionFileResult>> ExecuteAsync(
        DeleteSubmissionFileRequest request,
        CancellationToken cancellationToken = default)
    {
        var sessionResult = await ExecutionScope.GetOrLoadAsync(
            request.SubmissionId,
            submissionInfrastructure,
            evaluationService,
            cancellationToken);

        if (sessionResult.IsFailure)
        {
            return sessionResult.Error;
        }

        var session = sessionResult.Value;

        if (session.IsFinalised)
        {
            return Error.Forbidden(ErrorCodes.SubmissionAlreadyFinalised);
        }

        var now = _timeProvider.GetUtcNow();
        SubmissionFileRecord? savedRecord = null;
        var previousStatus = SubmissionFileStatus.AwaitingUpload;
        var binaryDeleted = false;

        for (var attempt = 0; attempt < MaxConcurrencyAttempts; attempt++)
        {
            var recordResult = await ExecutionScope.StepAsync(
                SubmissionProcessCatalog.GetFileEnvelope,
                () => fileStore.GetEnvelopeAsync(request.SubmissionId, request.FileId, cancellationToken),
                loaded => new ProcessStepDetails(
                    Outcome: loaded is null ? SubmissionProcessOutcome.Missing : SubmissionProcessOutcome.Succeeded,
                    ItemCount: loaded is null ? 0 : 1,
                    Summary: loaded is null
                        ? $"File '{request.FileId}' not found."
                        : $"Loaded file envelope '{loaded.Envelope.FileId}' ({loaded.Envelope.Status})."));

            if (recordResult.IsFailure)
            {
                return recordResult.Error;
            }

            if (recordResult.Value is null)
            {
                return Error.NotFound(
                    ErrorCodes.FileNotFound,
                    new { request.SubmissionId, request.FileId });
            }

            var record = recordResult.Value;
            var envelope = record.Envelope;
            previousStatus = envelope.Status;

            if (envelope.Status == SubmissionFileStatus.Deleted)
            {
                savedRecord = record;
                break;
            }

            // Delete ephemeral landing binary or Core draft content binary (never quarantine/audit/security-flags).
            var deletedLanding = false;
            var deletedCore = false;

            if (!string.IsNullOrWhiteSpace(envelope.LandingBlobName) &&
                (envelope.BinaryState == FileBinaryState.Landing ||
                 envelope.Status is SubmissionFileStatus.AwaitingUpload or SubmissionFileStatus.Scanning or SubmissionFileStatus.PostProcessing))
            {
                var landingDeleteResult = await ExecutionScope.StepAsync(
                    SubmissionProcessCatalog.DeleteFileBinary,
                    () => landingBlobStore.DeleteLandingBlobAsync(envelope.LandingBlobName, cancellationToken),
                    deleted => new ProcessStepDetails(
                        ItemCount: deleted ? 1 : 0,
                        Summary: deleted ? "Deleted Landing blob." : "No Landing blob present."));

                if (landingDeleteResult.IsSuccess && landingDeleteResult.Value)
                {
                    deletedLanding = true;
                }
            }

            if (envelope.BinaryState == FileBinaryState.CoreDraft ||
                envelope.Status == SubmissionFileStatus.Ready)
            {
                var coreDeleteResult = await ExecutionScope.StepAsync(
                    SubmissionProcessCatalog.DeleteFileBinary,
                    () => fileStore.DeleteContentAsync(request.SubmissionId, request.FileId, cancellationToken),
                    deleted => new ProcessStepDetails(
                        ItemCount: deleted ? 1 : 0,
                        Summary: deleted ? "Deleted Core draft content blob." : "No Core draft content blob present."));

                if (coreDeleteResult.IsFailure)
                {
                    return coreDeleteResult.Error;
                }

                deletedCore = coreDeleteResult.Value;
            }

            binaryDeleted = deletedLanding || deletedCore;
            envelope.MarkDeleted(now, binaryDeleted);

            var saveResult = await ExecutionScope.StepAsync(
                SubmissionProcessCatalog.SaveFileEnvelope,
                () => fileStore.SaveEnvelopeAsync(envelope, record.ETag, cancellationToken),
                _ => new ProcessStepDetails(
                    ItemCount: 1,
                    Summary: $"Transitioned file envelope '{request.FileId}' to Deleted."));

            if (saveResult.IsSuccess)
            {
                savedRecord = saveResult.Value;
                break;
            }

            if (saveResult.Error.Type != ErrorType.Conflict || attempt == MaxConcurrencyAttempts - 1)
            {
                return saveResult.Error;
            }
        }

        await TryCancelBookmarkAsync(request.SubmissionId, request.FileId, now, cancellationToken);

        var finalEnvelope = savedRecord!.Envelope;
        var dto = SubmissionFilePublicMapper.FromEnvelope(finalEnvelope, now, fileOptions.Value.ScanTimeoutMinutes);

        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.Succeeded,
            httpStatus: 200,
            message: $"Deleted file '{request.FileId}' from draft submission.",
            details: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["fileId"] = request.FileId.ToString(),
                ["previousStatus"] = previousStatus.ToString(),
                ["binaryDeleted"] = binaryDeleted.ToString()
            });

        instrumentation.SubmissionFileDeleted(
            request.SubmissionId,
            request.FileId,
            binaryDeleted,
            previousStatus.ToString());

        return new DeleteSubmissionFileResult(dto, binaryDeleted);
    }

    private async Task TryCancelBookmarkAsync(Guid submissionId, Guid fileId, DateTimeOffset utcNow, CancellationToken cancellationToken)
    {
        try
        {
            var scopedKey = FileAwaitExternalScanWorkflowStep.BuildCorrelationKey(submissionId, fileId);
            var existing = await bookmarkStore.GetAsync(
                PipelineNames.FileUploadPreflight,
                scopedKey,
                cancellationToken);
            var record = existing is { IsSuccess: true } ? existing.Value : null;

            if (record is null)
            {
                var legacy = await bookmarkStore.GetAsync(
                    PipelineNames.FileUploadPreflight,
                    fileId.ToString(),
                    cancellationToken);
                if (legacy is { IsSuccess: true, Value: { } legacyRec } &&
                    legacyRec.Bookmark.EntityRef is not null &&
                    legacyRec.Bookmark.EntityRef.TryGetValue("submissionId", out var subRef) &&
                    string.Equals(subRef, submissionId.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    record = legacyRec;
                }
            }

            if (record is { Bookmark.Status: WorkflowBookmarkStatus.Suspended })
            {
                var cancelled = record.Bookmark with
                {
                    Status = WorkflowBookmarkStatus.Cancelled,
                    CompletedAtUtc = utcNow,
                    UpdatedAtUtc = utcNow,
                    FailureSummary = "Dismissed/deleted by caller prior to triage completion."
                };
                await bookmarkStore.SaveAsync(cancelled, record.ETag, cancellationToken);
            }
        }
        catch
        {
            // Best-effort bookmark cancellation; file deletion already succeeded.
        }
    }
}
