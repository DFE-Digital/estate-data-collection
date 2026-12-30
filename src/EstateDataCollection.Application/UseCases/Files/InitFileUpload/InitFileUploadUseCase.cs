using System.Text.Json;
using System.Text.RegularExpressions;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Workflow.ContextItems;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Engine.Models;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Routing;
using EstateDataCollection.Common.Telemetry;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Files.InitFileUpload;

public sealed class InitFileUploadUseCase(
    ISubmissionInfrastructure submissionInfrastructure,
    ISubmissionEvaluationService evaluationService,
    ISubmissionFileStore fileStore,
    ILandingBlobStore landingBlobStore,
    ISasTokenGenerator sasTokenGenerator,
    IPipelineDispatcher pipelineDispatcher,
    IWorkflowBookmarkStore bookmarkStore,
    IOptions<ValidationOptions> validationOptions,
    IOptions<FileManagementOptions> fileOptions,
    InitFileUploadUseCaseInstrumentation instrumentation,
    IActorContext? actorContext = null,
    ISubmissionLeaseProvider? leaseProvider = null,
    IIdempotencyStore? idempotencyStore = null,
    TimeProvider? timeProvider = null
) : IUseCase<InitFileUploadResult, InitFileUploadRequest>
{
    public const int DefaultRetryAfterSeconds = 5;
    private const string IdempotencyScope = "init-file-upload";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private static readonly Regex UuidV7Regex = new(
        "^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<Result<InitFileUploadResult>> ExecuteAsync(
        InitFileUploadRequest request,
        CancellationToken cancellationToken = default)
    {
        instrumentation.InitialisingFileUpload(
            request.SubmissionId,
            request.FileName ?? string.Empty,
            request.ContentType ?? string.Empty,
            request.SizeBytes);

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

        var resolvedSchema = await evaluationService.ResolveSchemaForSessionAsync(session, cancellationToken);
        if (resolvedSchema.IsFailure)
        {
            return resolvedSchema.Error;
        }

        var schemaMeta = resolvedSchema.Value.Metadata;
        ExecutionScope.Current?.SetResolvedSchema(schemaMeta.Version, schemaMeta.SemanticVersion);

        if (schemaMeta.IsRetired)
        {
            return Error.Validation(
                ErrorCodes.SchemaRetired,
                new
                {
                    SchemaName = schemaMeta.Name,
                    schemaMeta.Version
                });
        }

        IAsyncDisposable? submissionLease = null;
        if (leaseProvider is not null)
        {
            var leaseResult = await leaseProvider.TryAcquireLeaseAsync(
                session.SubmissionId,
                TimeSpan.FromSeconds(15),
                cancellationToken);
            if (leaseResult.IsFailure)
            {
                return leaseResult.Error;
            }

            submissionLease = leaseResult.Value;
        }

        await using var _ = submissionLease;

        var existingListResult = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.ListFileEnvelopes,
            () => fileStore.ListEnvelopesAsync(session.SubmissionId, cancellationToken),
            items => new ProcessStepDetails(
                ItemCount: items.Count,
                Summary: $"Loaded {items.Count} existing file envelope(s) for quota checks."));

        if (existingListResult.IsFailure)
        {
            return existingListResult.Error;
        }

        var now = _timeProvider.GetUtcNow();
        var ownerOrgKey = actorContext.GetOwnerOrganisationKey();
        var requestFingerprint =
            $"{session.SubmissionId:D}|{request.FileName?.Trim()}|{request.ContentType?.Trim()}|{request.SizeBytes}|{request.Category?.Trim()}|{request.ClientFileId?.ToString("D")}";

        if (idempotencyStore is not null && !string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            var existingIdem = await idempotencyStore.TryGetAsync(
                IdempotencyScope,
                ownerOrgKey,
                request.IdempotencyKey,
                cancellationToken);
            if (existingIdem is { IsSuccess: true, Value: { } cachedRecord })
            {
                if (!string.Equals(cachedRecord.RequestFingerprint, requestFingerprint, StringComparison.Ordinal))
                {
                    return Error.Conflict(ErrorCodes.IdempotencyKeyConflict);
                }

                var replayed = JsonSerializer.Deserialize<InitFileUploadResult>(cachedRecord.ResponseJson);
                if (replayed is not null)
                {
                    return replayed;
                }
            }
        }

        var existingEnvelopes = existingListResult.Value.Select(r => r.Envelope).ToArray();

        Guid fileId;
        if (request.ClientFileId.HasValue)
        {
            var candidateId = request.ClientFileId.Value;
            if (candidateId == Guid.Empty || !UuidV7Regex.IsMatch(candidateId.ToString("D")))
            {
                return Error.Validation(
                    ErrorCodes.FileUploadInitFailed,
                    new { Message = "clientFileId must be a valid RFC 9562 UUID version 7." });
            }

            if (existingEnvelopes.Any(e => e.FileId == candidateId))
            {
                return Error.Validation(
                    ErrorCodes.FileUploadInitFailed,
                    new { Message = $"A file upload with clientFileId '{candidateId:D}' already exists on this submission." });
            }

            fileId = candidateId;
        }
        else
        {
            fileId = Guid.CreateVersion7();
        }

        var preflightItem = new FileUploadPreflightContextItem
        {
            SubmissionId = session.SubmissionId,
            FileId = fileId,
            FileName = request.FileName,
            ContentType = request.ContentType,
            SizeBytes = request.SizeBytes,
            Category = request.Category,
            ClientMetadata = request.ClientMetadata,
            OwnerOrgKey = ownerOrgKey,
            UploadedByActorId = actorContext?.IsAuthenticated == true ? actorContext.ActorId : null,
            CorrelationId = request.CorrelationId,
            ExistingEnvelopes = existingEnvelopes,
            UtcNow = now
        };

        var scopeContext = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["submission.id"] = session.SubmissionId.ToString(),
            ["file.id"] = fileId.ToString(),
            ["schema.name"] = schemaMeta.Name,
            ["schema.version"] = schemaMeta.Version.ToString()
        };

        var pipelineRun = await pipelineDispatcher.RunDirectContextForEventAsync(
            new FileUploadRequestedEvent(session.SubmissionId, fileId),
            new PipelineContextRunInput(
                Options: validationOptions.Value,
                ContextItems:
                [
                    new SchemaContextItem(resolvedSchema.Value, schemaMeta.EffectiveValidationPolicy, schemaMeta.FilePolicy),
                    preflightItem
                ],
                SubmissionId: session.SubmissionId,
                ScopeContext: scopeContext,
                OriginExecutionId: ExecutionScope.Current?.ExecutionId),
            cancellationToken);

        if (pipelineRun.IsFailure)
        {
            return pipelineRun.Error;
        }

        await using var executionResult = pipelineRun.Value;
        if (executionResult.State is WorkflowFailedInfo failed)
        {
            instrumentation.FileUploadPreflightRejected(
                session.SubmissionId,
                failed.Error.Code,
                failed.Error.Description);
            return failed.Error;
        }

        if (preflightItem.ValidatedInput is null)
        {
            return Error.Unexpected(
                ErrorCodes.FileUploadInitFailed,
                new { Message = "File upload preflight did not produce validated upload inputs." });
        }

        var validated = preflightItem.ValidatedInput;
        var landingBlobName = landingBlobStore.BuildLandingBlobName(session.SubmissionId, fileId);

        var sasResult = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.MintFileUploadSas,
            () => sasTokenGenerator.GenerateUploadSasAsync(
                session.SubmissionId,
                fileId,
                landingBlobName,
                cancellationToken),
            sas => new ProcessStepDetails(
                ItemCount: 1,
                Summary: $"Minted direct upload SAS expiring at {sas.ExpiresAtUtc:O}."));

        if (sasResult.IsFailure)
        {
            await TryCancelBookmarkAsync(session.SubmissionId, fileId, $"SAS mint failed: {sasResult.Error.Code}", cancellationToken);
            return sasResult.Error;
        }

        var sasToken = sasResult.Value;
        var envelope = SubmissionFileEnvelope.Create(
            submissionId: session.SubmissionId,
            ownerOrgKey: ownerOrgKey,
            originalFileName: validated.OriginalFileName,
            sanitisedFileName: validated.SanitisedFileName,
            extension: validated.Extension,
            declaredContentType: validated.DeclaredContentType,
            declaredSizeBytes: validated.DeclaredSizeBytes,
            createdAtUtc: now,
            uploadExpiresAtUtc: sasToken.ExpiresAtUtc,
            landingBlobName: landingBlobName,
            fileId: fileId,
            initExecutionId: ExecutionScope.Current?.ExecutionId,
            uploadedByActorId: preflightItem.UploadedByActorId,
            correlationId: preflightItem.CorrelationId,
            category: validated.Category,
            clientMetadata: validated.ClientMetadata);

        var saveResult = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.SaveFileEnvelope,
            () => fileStore.SaveEnvelopeAsync(envelope, expectedETag: null, cancellationToken),
            saved => new ProcessStepDetails(
                ItemCount: 1,
                Summary: $"Created permanent file envelope '{saved.Envelope.FileId}' (AwaitingUpload)."));

        if (saveResult.IsFailure)
        {
            await TryCancelBookmarkAsync(session.SubmissionId, fileId, $"Envelope save failed: {saveResult.Error.Code}", cancellationToken);
            return saveResult.Error;
        }

        EstateDataCollectionTelemetry.FileUploadsInitiated.Add(
            1,
            new KeyValuePair<string, object?>("schema.name", schemaMeta.Name),
            new KeyValuePair<string, object?>("file.extension", validated.Extension),
            new KeyValuePair<string, object?>("file.category", validated.Category ?? "uncategorised"));

        var statusUrl = AppRoutes.PublicApi.SubmissionFileDetail(session.SubmissionId, fileId);
        var auditDetails = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["fileId"] = fileId.ToString(),
            ["fileName"] = validated.SanitisedFileName,
            ["extension"] = validated.Extension,
            ["declaredSizeBytes"] = validated.DeclaredSizeBytes.ToString(),
            ["uploadExpiresAtUtc"] = sasToken.ExpiresAtUtc.ToUniversalTime().ToString("O")
        };
        if (!string.IsNullOrWhiteSpace(validated.Category))
        {
            auditDetails["category"] = validated.Category;
        }

        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.AwaitingExternal,
            httpStatus: 202,
            message: FileMessages.AwaitingUploadAndDefenderScan(fileId),
            details: auditDetails);

        instrumentation.FileUploadInitialised(
            session.SubmissionId,
            fileId,
            validated.SanitisedFileName,
            sasToken.ExpiresAtUtc);

        var publicDto = SubmissionFilePublicMapper.FromEnvelope(
            saveResult.Value.Envelope,
            now,
            fileOptions.Value.ScanTimeoutMinutes);

        var etag = SubmissionFilePublicMapper.FormatItemETag(
            saveResult.Value.ETag,
            saveResult.Value.Envelope,
            SubmissionFileStatus.AwaitingUpload,
            isScanStale: false);

        var initResult = new InitFileUploadResult(
            File: publicDto,
            UploadUrl: sasToken.UploadUrl,
            UploadHttpMethod: sasToken.HttpMethod,
            RequiredHeaders: sasToken.RequiredHeaders,
            UploadExpiresAtUtc: sasToken.ExpiresAtUtc,
            StatusUrl: statusUrl,
            RetryAfterSeconds: DefaultRetryAfterSeconds,
            ETag: etag);

        if (idempotencyStore is not null && !string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            await idempotencyStore.SaveAsync(
                IdempotencyScope,
                ownerOrgKey,
                request.IdempotencyKey,
                requestFingerprint,
                JsonSerializer.Serialize(initResult),
                TimeSpan.FromMinutes(Math.Max(5, fileOptions.Value.SasExpiryMinutes)),
                cancellationToken);
        }

        return initResult;
    }

    private async Task TryCancelBookmarkAsync(Guid submissionId, Guid fileId, string reason, CancellationToken cancellationToken)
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
                var now = _timeProvider.GetUtcNow();
                var cancelled = record.Bookmark with
                {
                    Status = WorkflowBookmarkStatus.Cancelled,
                    CompletedAtUtc = now,
                    UpdatedAtUtc = now,
                    FailureSummary = reason
                };
                await bookmarkStore.SaveAsync(cancelled, record.ETag, cancellationToken);
            }
        }
        catch
        {
            // Best-effort cleanup of preflight bookmark when SAS/envelope commit fails.
        }
    }
}
