using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Organisations;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Files.DownloadSubmissionFileContent;

/// <summary>
/// Config-gated (<c>Files:Download:Enabled</c>, default <c>false</c>) non-buffered streaming download
/// for verified <see cref="SubmissionFileStatus.Ready"/> clean binaries stored in Core Storage.
/// </summary>
public sealed class DownloadSubmissionFileContentUseCase(
    ISubmissionInfrastructure submissionInfrastructure,
    ISubmissionEvaluationService evaluationService,
    ISubmissionFileStore fileStore,
    IOptions<FileManagementOptions> fileOptions,
    DownloadSubmissionFileContentUseCaseInstrumentation instrumentation,
    IActorContext? actorContext = null
) : IUseCase<DownloadSubmissionFileContentResult, DownloadSubmissionFileContentRequest>
{
    public async Task<Result<DownloadSubmissionFileContentResult>> ExecuteAsync(
        DownloadSubmissionFileContentRequest request,
        CancellationToken cancellationToken = default)
    {
        var opts = fileOptions.Value;
        if (!opts.Download.Enabled)
        {
            return Error.Forbidden(ErrorCodes.FileDownloadDisabled);
        }

        var sessionResult = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.GetSession,
            () => submissionInfrastructure.GetSessionAsync(request.SubmissionId, cancellationToken),
            loaded => new ProcessStepDetails(
                Summary: loaded.IsFinalised ? SubmissionMessages.SessionFinalised : SubmissionMessages.DraftSessionLoaded));

        if (sessionResult.IsFailure)
        {
            return sessionResult.Error;
        }

        var session = sessionResult.Value;
        ExecutionScope.Current?.SetSubmissionContext(
            session,
            evaluationService.BuildAuditIdentifier(session));

        var ownershipCheck = SubmissionOwnershipGuard.Authorise(session, actorContext);
        if (ownershipCheck.IsFailure)
        {
            return ownershipCheck.Error;
        }

        if (opts.Download.DraftOnly && session.IsFinalised)
        {
            return Error.Forbidden(
                ErrorCodes.FileDownloadDisabled.ToString(),
                FileMessages.FileDownloadDraftOnlyRestriction);
        }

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

        var envelope = recordResult.Value.Envelope;
        if (envelope.Status != SubmissionFileStatus.Ready)
        {
            return Error.Conflict("File.NotReady", FileMessages.FileNotDownloadableState);
        }

        var maxStreamBytes = opts.EffectiveDownloadMaxStreamBytes;
        if (envelope.EffectiveSizeBytes > maxStreamBytes)
        {
            return Error.Validation(
                ErrorCodes.FileTooLarge,
                new { Message = FileMessages.FileDownloadExceedsStreamLimit(envelope.EffectiveSizeBytes, maxStreamBytes) });
        }

        var contentType = envelope.DetectedContentType ?? envelope.DeclaredContentType;
        var streamResult = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.DownloadFileContent,
            () => fileStore.OpenContentReadAsync(
                request.SubmissionId,
                request.FileId,
                envelope.SanitisedFileName,
                contentType,
                cancellationToken),
            stream => new ProcessStepDetails(
                ItemCount: 1,
                Summary: $"Opened non-buffered download stream for '{stream.FileName}' ({stream.ContentLength} bytes)."));

        if (streamResult.IsFailure)
        {
            return streamResult.Error;
        }

        if (opts.ReadAuditMode == FileReadAuditMode.None)
        {
            ExecutionScope.Current?.SuppressAudit();
        }
        else
        {
            ExecutionScope.Current?.SetAuditOutcome(
                outcomeStatus: SubmissionAuditOutcomeStatus.Succeeded,
                httpStatus: 200,
                message: $"Downloaded clean content for file '{request.FileId}'.",
                details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["fileId"] = request.FileId.ToString(),
                    ["fileName"] = envelope.SanitisedFileName,
                    ["contentLength"] = streamResult.Value.ContentLength.ToString()
                });
        }

        instrumentation.StreamingFileContent(
            request.SubmissionId,
            request.FileId,
            streamResult.Value.FileName,
            streamResult.Value.ContentLength);

        return new DownloadSubmissionFileContentResult(streamResult.Value);
    }
}
