using System.Diagnostics;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Telemetry;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Files.HandleFileScanVerdict;

/// <summary>
/// Handles Microsoft Defender for Storage <c>Microsoft.Security.MalwareScanningResult</c> verdicts.
/// Transitions the durable <c>file-upload-preflight</c> bookmark, links <c>OriginExecutionId</c>,
/// executes the matching triage pipeline (<c>file-clean-triage</c>, <c>file-malicious-triage</c>, or
/// <c>file-scan-failed-triage</c>), owns Core blob persistence &amp; ETag-guarded envelope updates,
/// never resurrects <c>Deleted</c> files, distinguishes transient vs permanent errors, and dispatches
/// <see cref="FileTriagedEvent"/> (ADR 0023, ADR 0031, ADR 0032, ADR 0033).
/// </summary>
public sealed class HandleFileScanVerdictUseCase(
    ISubmissionInfrastructure submissionInfrastructure,
    ISubmissionEvaluationService evaluationService,
    ISubmissionFileStore fileStore,
    ILandingBlobStore landingBlobStore,
    IPipelineDispatcher pipelineDispatcher,
    IWorkflowBookmarkStore bookmarkStore,
    IOptions<ValidationOptions> validationOptions,
    IOptions<FileManagementOptions> fileOptions,
    HandleFileScanVerdictUseCaseInstrumentation instrumentation
) : IUseCase<HandleFileScanVerdictResult, HandleFileScanVerdictRequest>
{
    public async Task<Result<HandleFileScanVerdictResult>> ExecuteAsync(
        HandleFileScanVerdictRequest request,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var now = request.OccurredAtUtc ?? DateTimeOffset.UtcNow;

        instrumentation.ProcessingVerdict(
            request.SubmissionId,
            request.FileId,
            request.Verdict.ToString(),
            request.DefenderCorrelationId);

        var sessionResult = await submissionInfrastructure.GetSessionAsync(request.SubmissionId, cancellationToken);
        var session = sessionResult.IsSuccess ? sessionResult.Value : null;
        if (session is not null)
        {
            ExecutionScope.Current?.SetSubmissionContext(session);
        }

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
            return TransientFailure(request, envelopeResult.Error);
        }

        var record = envelopeResult.Value;
        var bookmarkRecord = await LookupPreflightBookmarkAsync(request.SubmissionId, request.FileId, cancellationToken);

        if (record is null)
        {
            // Unknown file: unconditionally delete landing blob so orphaned bytes never linger.
            await landingBlobStore.DeleteLandingBlobAsync(request.LandingBlobName, cancellationToken);
            ExecutionScope.Current?.SetAuditOutcome(
                SubmissionAuditOutcomeStatus.Succeeded,
                message: $"Ignored Defender verdict for unknown file '{request.FileId}'; deleted landing blob.");

            return new HandleFileScanVerdictResult(
                request.SubmissionId,
                request.FileId,
                FinalStatus: null,
                Verdict: request.Verdict,
                WasIdempotentNoOp: true,
                Summary: "Unknown file envelope; landing blob cleaned up.");
        }

        var envelope = record.Envelope;
        var currentETag = record.ETag;
        var originExecutionId = envelope.InitExecutionId ?? bookmarkRecord?.Bookmark.OriginExecutionId;
        if (originExecutionId.HasValue)
        {
            ExecutionScope.Current?.SetOriginExecutionId(originExecutionId.Value);
        }

        // Never resurrect Deleted -> Ready. For Malicious verdicts against a deleted file, still run
        // malicious triage (optional quarantine + unconditional landing delete + org security flag).
        if (envelope.Status == SubmissionFileStatus.Deleted)
        {
            if (request.Verdict == FileScanVerdict.Malicious)
            {
                await RunMaliciousTriageForDeletedEnvelopeAsync(request, envelope, session, now, cancellationToken);
                RecordVerdictMetrics("malicious", sw.Elapsed.TotalMilliseconds);
                await TransitionBookmarkAsync(bookmarkRecord, isSuccess: true, PipelineNames.FileMaliciousTriage, "Malicious verdict processed for already-deleted file.", now, cancellationToken);
            }
            else
            {
                await landingBlobStore.DeleteLandingBlobAsync(request.LandingBlobName, cancellationToken);
                await TransitionBookmarkAsync(bookmarkRecord, isSuccess: false, null, "File was deleted before verdict completed.", now, cancellationToken, cancel: true);
            }

            ExecutionScope.Current?.SetAuditOutcome(
                SubmissionAuditOutcomeStatus.Succeeded,
                message: $"Preserved Deleted state for file '{request.FileId}' (verdict={request.Verdict}); landing cleaned up.");

            return new HandleFileScanVerdictResult(
                request.SubmissionId,
                request.FileId,
                FinalStatus: SubmissionFileStatus.Deleted,
                Verdict: request.Verdict,
                WasIdempotentNoOp: true,
                Summary: "Envelope already Deleted; preserved terminal state.");
        }

        // Idempotent no-op for already-finalised/terminal envelopes (Ready, Promoted, Unsafe, Invalid, ScanFailed, Expired).
        if (envelope.Status == SubmissionFileStatus.Ready || envelope.IsTerminal)
        {
            await landingBlobStore.DeleteLandingBlobAsync(request.LandingBlobName, cancellationToken);
            ExecutionScope.Current?.SetAuditOutcome(
                SubmissionAuditOutcomeStatus.Succeeded,
                message: $"Idempotent skip for Defender verdict on file '{request.FileId}' already in status '{envelope.Status}'.");

            return new HandleFileScanVerdictResult(
                request.SubmissionId,
                request.FileId,
                FinalStatus: envelope.Status,
                Verdict: request.Verdict,
                WasIdempotentNoOp: true,
                Summary: $"File already in status '{envelope.Status}'.");
        }

        return request.Verdict switch
        {
            FileScanVerdict.Clean when string.IsNullOrWhiteSpace(request.ScannedETag) =>
                await HandleScanFailedVerdictAsync(
                    request with { FailureDetail = "Clean verdict omitted required ScannedETag (fail-closed TOCTOU guard)." },
                    envelope, currentETag, session, bookmarkRecord, now, sw, cancellationToken),
            FileScanVerdict.Clean => await HandleCleanVerdictAsync(
                request, envelope, currentETag, session, bookmarkRecord, now, sw, cancellationToken),
            FileScanVerdict.Malicious => await HandleMaliciousVerdictAsync(
                request, envelope, currentETag, session, bookmarkRecord, now, sw, cancellationToken),
            _ => await HandleScanFailedVerdictAsync(
                request, envelope, currentETag, session, bookmarkRecord, now, sw, cancellationToken)
        };
    }

    private async Task<Result<HandleFileScanVerdictResult>> HandleCleanVerdictAsync(
        HandleFileScanVerdictRequest request,
        SubmissionFileEnvelope envelope,
        string? currentETag,
        SubmissionSession? session,
        WorkflowBookmarkRecord? bookmarkRecord,
        DateTimeOffset now,
        Stopwatch sw,
        CancellationToken cancellationToken)
    {
        ResolvedSchema? resolvedSchema = null;
        if (session is not null)
        {
            var schemaRes = await evaluationService.ResolveSchemaForSessionAsync(session, cancellationToken);
            if (schemaRes.IsSuccess)
            {
                resolvedSchema = schemaRes.Value;
            }
        }

        var existingEnvelopesResult = await fileStore.ListEnvelopesAsync(request.SubmissionId, cancellationToken);
        var existingEnvelopes = existingEnvelopesResult.IsSuccess
            ? existingEnvelopesResult.Value.Select(r => r.Envelope).ToArray()
            : Array.Empty<SubmissionFileEnvelope>();

        // Mark PostProcessing (ETag-guarded).
        envelope.MarkPostProcessing(now, request.ScannedETag, request.DefenderCorrelationId);
        var postProcSave = await fileStore.SaveEnvelopeAsync(envelope, expectedETag: currentETag, cancellationToken);
        if (postProcSave.IsFailure)
        {
            if (postProcSave.Error.Type == ErrorType.Conflict)
            {
                // Re-check whether a concurrent DELETE or triage won.
                var refreshed = await fileStore.GetEnvelopeAsync(request.SubmissionId, request.FileId, cancellationToken);
                if (refreshed.IsSuccess && refreshed.Value is { Envelope.Status: SubmissionFileStatus.Deleted or SubmissionFileStatus.Ready })
                {
                    await landingBlobStore.DeleteLandingBlobAsync(request.LandingBlobName, cancellationToken);
                    return new HandleFileScanVerdictResult(
                        request.SubmissionId,
                        request.FileId,
                        FinalStatus: refreshed.Value.Envelope.Status,
                        Verdict: request.Verdict,
                        WasIdempotentNoOp: true);
                }
            }

            return TransientFailure(request, postProcSave.Error);
        }

        currentETag = postProcSave.Value.ETag;

        var triageItem = new FileTriageContextItem
        {
            Envelope = envelope,
            ExistingSubmissionEnvelopes = existingEnvelopes,
            EffectiveFilePolicy = resolvedSchema?.Metadata.FilePolicy,
            FileOptions = fileOptions.Value,
            Verdict = FileScanVerdict.Clean,
            ScannedETag = request.ScannedETag,
            DefenderCorrelationId = request.DefenderCorrelationId,
            OccurredAtUtc = now
        };

        var contextItems = new List<Application.Workflow.Engine.Interfaces.IWorkflowContextItem> { triageItem };
        if (resolvedSchema is not null)
        {
            contextItems.Add(new SchemaContextItem(
                resolvedSchema,
                resolvedSchema.Metadata.EffectiveValidationPolicy,
                resolvedSchema.Metadata.FilePolicy));
        }

        var pipelineResult = await pipelineDispatcher.RunDirectContextForEventAsync(
            new FileScanCleanEvent(request.SubmissionId, request.FileId, request.ScannedETag, request.DefenderCorrelationId),
            new PipelineContextRunInput(
                ContextItems: contextItems,
                Options: validationOptions.Value,
                SubmissionId: request.SubmissionId,
                OriginExecutionId: envelope.InitExecutionId,
                ScopeContext: new Dictionary<string, string>
                {
                    ["fileId"] = request.FileId.ToString(),
                    ["verdict"] = FileScanVerdict.Clean.ToString()
                }),
            cancellationToken);

        if (pipelineResult.IsFailure)
        {
            return TransientFailure(request, pipelineResult.Error);
        }

        await using var execution = pipelineResult.Value;

        if (triageItem.IsTransientFailure || execution.State is WorkflowFailedInfo { IsTransient: true })
        {
            var errMsg = (execution.State as WorkflowFailedInfo)?.Summary ?? "Transient error during clean file triage.";
            instrumentation.TransientTriageFailure(request.SubmissionId, request.FileId, errMsg);
            return Error.Failure(ErrorCodes.StorageReadFailed, new { Message = errMsg, IsTransient = true });
        }

        var isCleanValid = execution.State is WorkflowCompletedInfo &&
                           triageItem.RejectionCode is null &&
                           triageItem.HasBufferedContent &&
                           triageItem.VerifiedSizeBytes.HasValue &&
                           !string.IsNullOrWhiteSpace(triageItem.VerifiedSha256);

        if (isCleanValid)
        {
            var detectedContentType = triageItem.DetectedContentType ?? envelope.DeclaredContentType;
            var sha256 = triageItem.VerifiedSha256!;
            var actualSize = triageItem.VerifiedSizeBytes!.Value;

            await using var contentStream = triageItem.OpenSeekableContentView()!;
            var saveContentResult = await ExecutionScope.StepAsync(
                SubmissionProcessCatalog.SaveFileContent,
                () => fileStore.SaveContentAsync(
                    request.SubmissionId,
                    request.FileId,
                    contentStream,
                    detectedContentType,
                    sha256,
                    cancellationToken),
                blobName => new ProcessStepDetails(
                    ItemCount: 1,
                    Summary: $"Stored verified clean binary at '{blobName}' ({actualSize:N0} bytes)."));

            if (saveContentResult.IsFailure)
            {
                return TransientFailure(request, saveContentResult.Error);
            }

            // Guard against concurrent DELETE while streaming/validating.
            envelope.MarkReady(
                readyAtUtc: DateTimeOffset.UtcNow,
                actualSizeBytes: actualSize,
                detectedContentType: detectedContentType,
                sha256: sha256,
                payloadContentBlobName: saveContentResult.Value,
                extractedMetadata: triageItem.ExtractedMetadata);

            var readySave = await fileStore.SaveEnvelopeAsync(envelope, expectedETag: currentETag, cancellationToken);
            if (readySave.IsFailure)
            {
                if (readySave.Error.Type == ErrorType.Conflict)
                {
                    var latest = await fileStore.GetEnvelopeAsync(request.SubmissionId, request.FileId, cancellationToken);
                    if (latest.IsSuccess && latest.Value is { Envelope.Status: SubmissionFileStatus.Deleted })
                    {
                        // Concurrent DELETE won — remove newly uploaded Core binary and landing blob; never resurrect.
                        await fileStore.DeleteContentAsync(request.SubmissionId, request.FileId, cancellationToken);
                        await landingBlobStore.DeleteLandingBlobAsync(request.LandingBlobName, cancellationToken);
                        await TransitionBookmarkAsync(bookmarkRecord, isSuccess: false, null, "File deleted concurrently during triage.", now, cancellationToken, cancel: true);
                        return new HandleFileScanVerdictResult(
                            request.SubmissionId,
                            request.FileId,
                            FinalStatus: SubmissionFileStatus.Deleted,
                            Verdict: request.Verdict,
                            WasIdempotentNoOp: true);
                    }
                }

                // Clean up orphaned Core content before returning transient failure.
                await fileStore.DeleteContentAsync(request.SubmissionId, request.FileId, cancellationToken);
                return TransientFailure(request, readySave.Error);
            }

            // Unconditionally delete Landing blob now that clean bytes are safely committed to Core Storage.
            await landingBlobStore.DeleteLandingBlobAsync(request.LandingBlobName, cancellationToken);

            await TransitionBookmarkAsync(bookmarkRecord, isSuccess: true, PipelineNames.FileCleanTriage, "Clean triage completed; file Ready.", DateTimeOffset.UtcNow, cancellationToken);

            sw.Stop();
            RecordVerdictMetrics("clean", sw.Elapsed.TotalMilliseconds, actualSize);
            instrumentation.FileReady(request.SubmissionId, request.FileId, actualSize, detectedContentType, sha256);

            ExecutionScope.Current?.SetAuditOutcome(
                SubmissionAuditOutcomeStatus.Succeeded,
                message: $"File '{envelope.SanitisedFileName}' ({request.FileId}) passed Defender and content validation -> Ready.");

            await pipelineDispatcher.DispatchEventAsync(
                new FileTriagedEvent(
                    request.SubmissionId,
                    request.FileId,
                    SubmissionFileStatus.Ready,
                    FileScanVerdict.Clean,
                    envelope.OwnerOrgKey),
                cancellationToken);

            return new HandleFileScanVerdictResult(
                request.SubmissionId,
                request.FileId,
                FinalStatus: SubmissionFileStatus.Ready,
                Verdict: FileScanVerdict.Clean,
                Summary: "Clean triage succeeded; file Ready.");
        }

        // Permanent rejection (spoofed MIME, macro, 0-byte, oversized, ETag mismatch, corrupt archive).
        await landingBlobStore.DeleteLandingBlobAsync(request.LandingBlobName, cancellationToken);

        var failureCode = triageItem.RejectionCode ?? FilePublicFailureCode.FileRejectedInvalidType;
        var publicReason = triageItem.RejectionPublicReason ?? FileMessages.GenericInvalidFailureReason;
        var internalDetail = triageItem.RejectionInternalDetail ?? "File failed post-scan content or integrity validation.";

        envelope.MarkInvalid(
            utcNow: DateTimeOffset.UtcNow,
            failureCode: failureCode,
            publicFailureReason: publicReason,
            internalFailureDetail: internalDetail,
            binaryDeletedAtUtc: DateTimeOffset.UtcNow);

        var invalidSave = await fileStore.SaveEnvelopeAsync(envelope, expectedETag: currentETag, cancellationToken);
        if (invalidSave.IsFailure && invalidSave.Error.Type != ErrorType.Conflict)
        {
            return TransientFailure(request, invalidSave.Error);
        }

        await TransitionBookmarkAsync(bookmarkRecord, isSuccess: false, PipelineNames.FileCleanTriage, internalDetail, DateTimeOffset.UtcNow, cancellationToken);

        sw.Stop();
        var verdictTag = triageItem.IsETagMismatch ? "etag_mismatch" : "invalid";
        RecordVerdictMetrics(verdictTag, sw.Elapsed.TotalMilliseconds);
        instrumentation.FileRejected(request.SubmissionId, request.FileId, nameof(SubmissionFileStatus.Invalid), verdictTag, internalDetail);

        ExecutionScope.Current?.SetAuditOutcome(
            SubmissionAuditOutcomeStatus.Rejected,
            message: $"File '{envelope.SanitisedFileName}' ({request.FileId}) rejected as Invalid: {internalDetail}");

        await pipelineDispatcher.DispatchEventAsync(
            new FileTriagedEvent(
                request.SubmissionId,
                request.FileId,
                SubmissionFileStatus.Invalid,
                FileScanVerdict.Clean,
                envelope.OwnerOrgKey),
            cancellationToken);

        // Permanent file rejection returns success to Event Grid so poison files never retry for 24h.
        return new HandleFileScanVerdictResult(
            request.SubmissionId,
            request.FileId,
            FinalStatus: SubmissionFileStatus.Invalid,
            Verdict: FileScanVerdict.Clean,
            Summary: internalDetail);
    }

    private async Task<Result<HandleFileScanVerdictResult>> HandleMaliciousVerdictAsync(
        HandleFileScanVerdictRequest request,
        SubmissionFileEnvelope envelope,
        string? currentETag,
        SubmissionSession? session,
        WorkflowBookmarkRecord? bookmarkRecord,
        DateTimeOffset now,
        Stopwatch sw,
        CancellationToken cancellationToken)
    {
        var triageItem = new FileTriageContextItem
        {
            Envelope = envelope,
            FileOptions = fileOptions.Value,
            Verdict = FileScanVerdict.Malicious,
            ScannedETag = request.ScannedETag,
            DefenderCorrelationId = request.DefenderCorrelationId,
            MalwareNames = request.MalwareNames,
            OccurredAtUtc = now
        };

        var pipelineResult = await pipelineDispatcher.RunDirectContextForEventAsync(
            new FileScanMaliciousEvent(
                request.SubmissionId,
                request.FileId,
                request.ScannedETag,
                request.DefenderCorrelationId,
                request.MalwareNames),
            new PipelineContextRunInput(
                ContextItems: [triageItem],
                Options: validationOptions.Value,
                SubmissionId: request.SubmissionId,
                OriginExecutionId: envelope.InitExecutionId,
                ScopeContext: new Dictionary<string, string>
                {
                    ["fileId"] = request.FileId.ToString(),
                    ["verdict"] = FileScanVerdict.Malicious.ToString()
                }),
            cancellationToken);

        if (pipelineResult.IsFailure)
        {
            return TransientFailure(request, pipelineResult.Error);
        }

        await using var execution = pipelineResult.Value;

        if (triageItem.IsTransientFailure)
        {
            return TransientFailure(request, Error.Failure(ErrorCodes.StorageUploadFailed, new { Message = "Transient failure deleting malicious landing blob." }));
        }

        envelope.MarkUnsafe(
            scanCompletedAtUtc: now,
            scannedETag: request.ScannedETag,
            defenderCorrelationId: request.DefenderCorrelationId,
            malwareNamesFound: request.MalwareNames,
            quarantineBlobName: triageItem.QuarantineBlobName,
            binaryDeletedAtUtc: DateTimeOffset.UtcNow);

        var saveResult = await fileStore.SaveEnvelopeAsync(envelope, expectedETag: currentETag, cancellationToken);
        if (saveResult.IsFailure && saveResult.Error.Type != ErrorType.Conflict)
        {
            return TransientFailure(request, saveResult.Error);
        }

        await TransitionBookmarkAsync(bookmarkRecord, isSuccess: true, PipelineNames.FileMaliciousTriage, "Malicious triage completed; file Unsafe and removed from Landing.", DateTimeOffset.UtcNow, cancellationToken);

        sw.Stop();
        RecordVerdictMetrics("malicious", sw.Elapsed.TotalMilliseconds);
        instrumentation.FileRejected(
            request.SubmissionId,
            request.FileId,
            nameof(SubmissionFileStatus.Unsafe),
            "malicious",
            "Defender malware detection");

        ExecutionScope.Current?.SetAuditOutcome(
            SubmissionAuditOutcomeStatus.Rejected,
            message: $"File '{envelope.SanitisedFileName}' ({request.FileId}) flagged Unsafe by Defender and removed from Landing.");

        await pipelineDispatcher.DispatchEventAsync(
            new FileTriagedEvent(
                request.SubmissionId,
                request.FileId,
                SubmissionFileStatus.Unsafe,
                FileScanVerdict.Malicious,
                envelope.OwnerOrgKey),
            cancellationToken);

        return new HandleFileScanVerdictResult(
            request.SubmissionId,
            request.FileId,
            FinalStatus: SubmissionFileStatus.Unsafe,
            Verdict: FileScanVerdict.Malicious,
            Summary: "Malicious file quarantined (if configured), deleted from landing, and security flag recorded.");
    }

    private async Task<Result<HandleFileScanVerdictResult>> HandleScanFailedVerdictAsync(
        HandleFileScanVerdictRequest request,
        SubmissionFileEnvelope envelope,
        string? currentETag,
        SubmissionSession? session,
        WorkflowBookmarkRecord? bookmarkRecord,
        DateTimeOffset now,
        Stopwatch sw,
        CancellationToken cancellationToken)
    {
        var triageItem = new FileTriageContextItem
        {
            Envelope = envelope,
            FileOptions = fileOptions.Value,
            Verdict = request.Verdict,
            DefenderCorrelationId = request.DefenderCorrelationId,
            ScanFailureDetail = request.FailureDetail ?? request.RawScanResultType,
            OccurredAtUtc = now
        };

        var pipelineResult = await pipelineDispatcher.RunDirectContextForEventAsync(
            new FileScanFailedEvent(
                request.SubmissionId,
                request.FileId,
                request.Verdict,
                request.DefenderCorrelationId,
                triageItem.ScanFailureDetail),
            new PipelineContextRunInput(
                ContextItems: [triageItem],
                Options: validationOptions.Value,
                SubmissionId: request.SubmissionId,
                OriginExecutionId: envelope.InitExecutionId,
                ScopeContext: new Dictionary<string, string>
                {
                    ["fileId"] = request.FileId.ToString(),
                    ["verdict"] = request.Verdict.ToString()
                }),
            cancellationToken);

        if (pipelineResult.IsFailure)
        {
            return TransientFailure(request, pipelineResult.Error);
        }

        await using var execution = pipelineResult.Value;

        if (triageItem.IsTransientFailure)
        {
            return TransientFailure(request, Error.Failure(ErrorCodes.StorageUploadFailed, new { Message = "Transient failure deleting scan-failed landing blob." }));
        }

        var detail = request.FailureDetail ?? $"Defender scan did not complete cleanly (verdict={request.Verdict}, raw='{request.RawScanResultType}').";
        envelope.MarkScanFailed(
            utcNow: now,
            verdict: request.Verdict,
            defenderCorrelationId: request.DefenderCorrelationId,
            internalFailureDetail: detail,
            binaryDeletedAtUtc: DateTimeOffset.UtcNow);

        var saveResult = await fileStore.SaveEnvelopeAsync(envelope, expectedETag: currentETag, cancellationToken);
        if (saveResult.IsFailure && saveResult.Error.Type != ErrorType.Conflict)
        {
            return TransientFailure(request, saveResult.Error);
        }

        await TransitionBookmarkAsync(bookmarkRecord, isSuccess: false, PipelineNames.FileScanFailedTriage, detail, DateTimeOffset.UtcNow, cancellationToken);

        sw.Stop();
        RecordVerdictMetrics("scan_failed", sw.Elapsed.TotalMilliseconds);
        instrumentation.FileRejected(request.SubmissionId, request.FileId, nameof(SubmissionFileStatus.ScanFailed), "scan_failed", detail);

        ExecutionScope.Current?.SetAuditOutcome(
            SubmissionAuditOutcomeStatus.Failed,
            message: $"Defender scan failed for file '{envelope.SanitisedFileName}' ({request.FileId}): {detail}");

        await pipelineDispatcher.DispatchEventAsync(
            new FileTriagedEvent(
                request.SubmissionId,
                request.FileId,
                SubmissionFileStatus.ScanFailed,
                request.Verdict,
                envelope.OwnerOrgKey),
            cancellationToken);

        return new HandleFileScanVerdictResult(
            request.SubmissionId,
            request.FileId,
            FinalStatus: SubmissionFileStatus.ScanFailed,
            Verdict: request.Verdict,
            Summary: detail);
    }

    private async Task RunMaliciousTriageForDeletedEnvelopeAsync(
        HandleFileScanVerdictRequest request,
        SubmissionFileEnvelope envelope,
        SubmissionSession? session,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var triageItem = new FileTriageContextItem
        {
            Envelope = envelope,
            FileOptions = fileOptions.Value,
            Verdict = FileScanVerdict.Malicious,
            ScannedETag = request.ScannedETag,
            DefenderCorrelationId = request.DefenderCorrelationId,
            MalwareNames = request.MalwareNames,
            OccurredAtUtc = now
        };

        var result = await pipelineDispatcher.RunDirectContextForEventAsync(
            new FileScanMaliciousEvent(
                request.SubmissionId,
                request.FileId,
                request.ScannedETag,
                request.DefenderCorrelationId,
                request.MalwareNames),
            new PipelineContextRunInput(
                ContextItems: [triageItem],
                Options: validationOptions.Value,
                SubmissionId: request.SubmissionId,
                OriginExecutionId: envelope.InitExecutionId),
            cancellationToken);

        if (result.IsSuccess)
        {
            await using var execution = result.Value;
        }
    }

    private async Task TransitionBookmarkAsync(
        WorkflowBookmarkRecord? bookmarkRecord,
        bool isSuccess,
        string? resumedPipelineName,
        string summary,
        DateTimeOffset utcNow,
        CancellationToken cancellationToken,
        bool cancel = false)
    {
        if (bookmarkRecord is null || bookmarkRecord.Bookmark.Status != WorkflowBookmarkStatus.Suspended)
        {
            return;
        }

        var execId = ExecutionScope.Current?.ExecutionId ?? Guid.CreateVersion7();
        var traceId = Activity.Current?.TraceId.ToString();

        var updated = cancel
            ? bookmarkRecord.Bookmark.MarkCancelled(utcNow, traceId: traceId, reason: summary)
            : isSuccess
                ? bookmarkRecord.Bookmark.MarkResumed(execId, traceId, resumedPipelineName, utcNow, summary)
                : bookmarkRecord.Bookmark.MarkFailed(execId, traceId, utcNow, failureSummary: summary, resumedPipelineName: resumedPipelineName);

        await bookmarkStore.SaveAsync(updated, expectedETag: bookmarkRecord.ETag, cancellationToken);
    }

    private async Task<WorkflowBookmarkRecord?> LookupPreflightBookmarkAsync(
        Guid submissionId,
        Guid fileId,
        CancellationToken cancellationToken)
    {
        var scopedKey = FileAwaitExternalScanWorkflowStep.BuildCorrelationKey(submissionId, fileId);
        var scopedLookup = await bookmarkStore.GetAsync(
            PipelineNames.FileUploadPreflight,
            scopedKey,
            cancellationToken);
        if (scopedLookup is { IsSuccess: true, Value: not null })
        {
            return scopedLookup.Value;
        }

        // Backwards-compatible fallback for legacy fileId-only bookmarks, strictly pinned to matching submissionId.
        var legacyLookup = await bookmarkStore.GetAsync(
            PipelineNames.FileUploadPreflight,
            fileId.ToString(),
            cancellationToken);
        if (legacyLookup is { IsSuccess: true, Value: { } legacyRecord } &&
            (legacyRecord.Bookmark.EntityRef is null ||
             !legacyRecord.Bookmark.EntityRef.TryGetValue("submissionId", out var refSubmissionId) ||
             string.Equals(refSubmissionId, submissionId.ToString(), StringComparison.OrdinalIgnoreCase)))
        {
            return legacyRecord;
        }

        return null;
    }

    private Result<HandleFileScanVerdictResult> TransientFailure(HandleFileScanVerdictRequest request, Error error)
    {
        instrumentation.TransientTriageFailure(request.SubmissionId, request.FileId, error.Description ?? error.Code);
        return error;
    }

    private static void RecordVerdictMetrics(string verdictTag, double durationMs, long? ingestedBytes = null)
    {
        EstateDataCollectionTelemetry.FileTriageVerdicts.Add(
            1,
            new KeyValuePair<string, object?>("verdict", verdictTag));

        EstateDataCollectionTelemetry.FileTriageDurationMs.Record(
            durationMs,
            new KeyValuePair<string, object?>("verdict", verdictTag));

        if (ingestedBytes is > 0)
        {
            EstateDataCollectionTelemetry.FileBytesIngested.Add(ingestedBytes.Value);
        }
    }
}
