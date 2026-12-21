using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Organisations;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Files.GetSubmissionFile;

public sealed class GetSubmissionFileUseCase(
    ISubmissionInfrastructure submissionInfrastructure,
    ISubmissionEvaluationService evaluationService,
    ISubmissionFileStore fileStore,
    IOptions<FileManagementOptions> fileOptions,
    GetSubmissionFileUseCaseInstrumentation instrumentation,
    IActorContext? actorContext = null
) : IUseCase<GetSubmissionFileResult, GetSubmissionFileRequest>
{
    public const int InFlightRetryAfterSeconds = 3;

    public async Task<Result<GetSubmissionFileResult>> ExecuteAsync(
        GetSubmissionFileRequest request,
        CancellationToken cancellationToken = default)
    {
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
        var opts = fileOptions.Value;
        var now = DateTimeOffset.UtcNow;

        var dto = SubmissionFilePublicMapper.FromEnvelope(record.Envelope, now, opts.ScanTimeoutMinutes);
        var etag = SubmissionFilePublicMapper.FormatItemETag(
            record.ETag,
            record.Envelope,
            dto.Status.Key,
            dto.IsScanStale);

        var isNotModified = SubmissionFilePublicMapper.ETagMatches(request.IfNoneMatch, etag);
        int? retryAfter = record.Envelope.IsInFlight(now) ? InFlightRetryAfterSeconds : null;

        if (opts.ReadAuditMode == FileReadAuditMode.None ||
            (opts.ReadAuditMode == FileReadAuditMode.ResponsesOnly && isNotModified))
        {
            ExecutionScope.Current?.SuppressAudit();
        }
        else
        {
            ExecutionScope.Current?.SetAuditOutcome(
                outcomeStatus: SubmissionAuditOutcomeStatus.Succeeded,
                httpStatus: isNotModified ? 304 : 200,
                message: isNotModified
                    ? $"File '{request.FileId}' unchanged (304 Not Modified)."
                    : $"Fetched file '{request.FileId}' status ({dto.Status.Name}).",
                details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["fileId"] = request.FileId.ToString(),
                    ["fileStatus"] = dto.Status.Name
                });
        }

        instrumentation.SubmissionFileFetched(
            request.SubmissionId,
            request.FileId,
            dto.Status.Name,
            isNotModified,
            dto.IsScanStale);

        return new GetSubmissionFileResult(
            File: dto,
            ETag: etag,
            IsNotModified: isNotModified,
            RetryAfterSeconds: retryAfter);
    }
}
