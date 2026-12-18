using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.UseCases.Files.MarkFileScanning;

/// <summary>
/// Handles Landing Storage <c>Microsoft.Storage.BlobCreated</c> Event Grid events.
/// Transitions ONLY <c>AwaitingUpload → Scanning</c> via Blob ETag optimistic concurrency;
/// immediately deletes rogue uploads targeting unknown or already-terminal <c>fileId</c> envelopes.
/// </summary>
public sealed class MarkFileScanningUseCase(
    ISubmissionInfrastructure submissionInfrastructure,
    ISubmissionFileStore fileStore,
    ILandingBlobStore landingBlobStore,
    MarkFileScanningUseCaseInstrumentation instrumentation
) : IUseCase<MarkFileScanningResult, MarkFileScanningRequest>
{
    private const int MaxConcurrencyRetries = 3;

    public async Task<Result<MarkFileScanningResult>> ExecuteAsync(
        MarkFileScanningRequest request,
        CancellationToken cancellationToken = default)
    {
        var now = request.OccurredAtUtc ?? DateTimeOffset.UtcNow;

        var sessionResult = await submissionInfrastructure.GetSessionAsync(request.SubmissionId, cancellationToken);
        if (sessionResult.IsSuccess)
        {
            ExecutionScope.Current?.SetSubmissionContext(sessionResult.Value);
        }

        for (var attempt = 1; attempt <= MaxConcurrencyRetries; attempt++)
        {
            var envelopeResult = await ExecutionScope.StepAsync(
                SubmissionProcessCatalog.GetFileEnvelope,
                () => fileStore.GetEnvelopeAsync(request.SubmissionId, request.FileId, cancellationToken),
                rec => new ProcessStepDetails(
                    ItemCount: rec is null ? 0 : 1,
                    Summary: rec is null
                        ? $"File envelope '{request.FileId}' not found."
                        : $"Loaded file envelope '{request.FileId}' (status={rec.Envelope.Status})."));

            if (envelopeResult.IsFailure)
            {
                return envelopeResult.Error;
            }

            var record = envelopeResult.Value;
            if (record is null)
            {
                // Rogue upload with no matching envelope: delete immediately.
                await landingBlobStore.DeleteLandingBlobAsync(request.LandingBlobName, cancellationToken);
                instrumentation.DeletedRogueLandingBlob(request.SubmissionId, request.FileId, request.LandingBlobName, "Unknown");
                ExecutionScope.Current?.SetAuditOutcome(
                    SubmissionAuditOutcomeStatus.Succeeded,
                    message: $"Deleted rogue landing blob '{request.LandingBlobName}' with no matching envelope.");

                return new MarkFileScanningResult(
                    request.SubmissionId,
                    request.FileId,
                    ResultingStatus: null,
                    TransitionedToScanning: false,
                    RogueBlobDeleted: true);
            }

            var envelope = record.Envelope;
            if (envelope.InitExecutionId.HasValue)
            {
                ExecutionScope.Current?.SetOriginExecutionId(envelope.InitExecutionId.Value);
            }

            if (envelope.IsTerminal)
            {
                await landingBlobStore.DeleteLandingBlobAsync(request.LandingBlobName, cancellationToken);
                instrumentation.DeletedRogueLandingBlob(
                    request.SubmissionId,
                    request.FileId,
                    request.LandingBlobName,
                    envelope.Status.ToString());
                ExecutionScope.Current?.SetAuditOutcome(
                    SubmissionAuditOutcomeStatus.Succeeded,
                    message: $"Deleted rogue late landing blob for terminal file '{request.FileId}' (status={envelope.Status}).");

                return new MarkFileScanningResult(
                    request.SubmissionId,
                    request.FileId,
                    ResultingStatus: envelope.Status,
                    TransitionedToScanning: false,
                    RogueBlobDeleted: true);
            }

            if (envelope.Status != SubmissionFileStatus.AwaitingUpload)
            {
                // Already Scanning / PostProcessing / Ready (idempotent duplicate or late BlobCreated after verdict).
                ExecutionScope.Current?.SetAuditOutcome(
                    SubmissionAuditOutcomeStatus.Succeeded,
                    message: $"Ignored BlobCreated for file '{request.FileId}' already in status '{envelope.Status}'.");

                return new MarkFileScanningResult(
                    request.SubmissionId,
                    request.FileId,
                    ResultingStatus: envelope.Status,
                    TransitionedToScanning: false,
                    RogueBlobDeleted: false);
            }

            envelope.MarkScanning(now);
            var saveResult = await ExecutionScope.StepAsync(
                SubmissionProcessCatalog.SaveFileEnvelope,
                () => fileStore.SaveEnvelopeAsync(envelope, expectedETag: record.ETag, cancellationToken),
                _ => new ProcessStepDetails(
                    ItemCount: 1,
                    Summary: $"Saved file envelope '{request.FileId}' in Scanning status."));

            if (saveResult.IsSuccess)
            {
                instrumentation.MarkedScanning(request.SubmissionId, request.FileId);
                ExecutionScope.Current?.SetAuditOutcome(
                    SubmissionAuditOutcomeStatus.AwaitingExternal,
                    message: $"File '{envelope.SanitisedFileName}' ({request.FileId}) uploaded to Landing Storage; awaiting Defender verdict.");

                return new MarkFileScanningResult(
                    request.SubmissionId,
                    request.FileId,
                    ResultingStatus: SubmissionFileStatus.Scanning,
                    TransitionedToScanning: true,
                    RogueBlobDeleted: false);
            }

            if (saveResult.Error.Type == ErrorType.Conflict && attempt < MaxConcurrencyRetries)
            {
                continue;
            }

            return saveResult.Error;
        }

        return Error.Conflict(ErrorCodes.StorageUploadFailed, new { Message = $"Exhausted ETag retries marking file '{request.FileId}' as Scanning." });
    }
}
