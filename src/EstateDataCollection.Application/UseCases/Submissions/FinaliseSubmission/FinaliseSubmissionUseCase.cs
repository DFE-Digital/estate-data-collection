using System.Text.Json;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Application.UseCases.Workflow.ProcessWorkflowOutbox;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Submissions;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Resolvers;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;

public class FinaliseSubmissionUseCase(
    ISubmissionInfrastructure infrastructure,
    ISubmissionEvaluationService evaluationService,
    IOptions<ValidationOptions> validationOptions,
    IOptions<ContractGroupOptions> contractGroupOptions,
    FinaliseSubmissionUseCaseInstrumentation instrumentation,
    IPipelineDispatcher pipelineDispatcher,
    ISubmissionFileReadinessEvaluator? fileReadinessEvaluator = null,
    ISubmissionFileStore? submissionFileStore = null,
    IActorContext? actorContext = null,
    IContractDialectRegistry? dialectRegistry = null,
    ISubmissionDraftAssembler? draftAssembler = null,
    IWorkflowOutboxStore? outboxStore = null,
    TimeProvider? timeProvider = null
) : IUseCase<FinaliseSubmissionResult, FinaliseSubmissionRequest>
{
    private readonly ISubmissionDraftAssembler _draftAssembler =
        draftAssembler ?? new SubmissionDraftAssembler(evaluationService, dialectRegistry ?? ContractDialectRegistry.Default);
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    public async Task<Result<FinaliseSubmissionResult>> ExecuteAsync(FinaliseSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        instrumentation.FinalisingSubmission(request.SubmissionId);

        var session = await ExecutionScope.GetOrLoadAsync(
            request.SubmissionId,
            infrastructure,
            evaluationService,
            cancellationToken);

        if (session.IsFailure)
        {
            instrumentation.SubmissionNotFound(request.SubmissionId);
            return session.Error;
        }

        if (session.Value.IsFinalised)
        {
            instrumentation.SubmissionAlreadyFinalised(request.SubmissionId);
            return Error.Forbidden(ErrorCodes.SubmissionAlreadyFinalised);
        }

        var inventory = await evaluationService.LoadDraftInventoryAsync(request.SubmissionId, cancellationToken);

        // When no timestamped draft chunks exist, verify the legacy/single draft.json exists before schema resolution
        // (preserving missing-draft behaviour when a session has no draft yet).
        Result<string>? preloadedSingleDraft = null;
        if (inventory.Count == 0)
        {
            preloadedSingleDraft = await evaluationService.AssembleStoredDraftAsync(request.SubmissionId, inventory, cancellationToken);
            if (preloadedSingleDraft.IsFailure)
            {
                instrumentation.DraftPayloadMissing(request.SubmissionId);
                return preloadedSingleDraft.Error;
            }
        }

        var resolvedSchema = await evaluationService.ResolveSchemaForSessionAsync(
            session.Value,
            cancellationToken);

        if (resolvedSchema.IsFailure)
        {
            return resolvedSchema.Error;
        }

        var resolvedSchemaMeta = resolvedSchema.Value.Metadata;
        ExecutionScope.Current?.SetResolvedSchema(
            resolvedSchemaMeta.Version,
            resolvedSchemaMeta.SemanticVersion);

        if (resolvedSchemaMeta.IsRetired)
        {
            return Error.Validation(
                ErrorCodes.SchemaRetired,
                new
                {
                    resolvedSchemaMeta.Name,
                    resolvedSchemaMeta.Version,
                    Message = SubmissionMessages.SchemaRetiredNoFinalisation(resolvedSchemaMeta.Name, resolvedSchemaMeta.Version)
                });
        }

        if (fileReadinessEvaluator is not null)
        {
            var fileReadinessResult = await fileReadinessEvaluator.EvaluateAsync(
                session.Value,
                resolvedSchemaMeta,
                cancellationToken);

            if (fileReadinessResult.IsFailure)
            {
                return fileReadinessResult.Error;
            }

            if (fileReadinessResult.Value.FinalisationBlockingError is { } fileBlockingError)
            {
                if (fileReadinessResult.Value.BlockingErrors.Count > 0)
                {
                    ExecutionScope.Current?.SetAuditContext(
                        validationErrors: fileReadinessResult.Value.BlockingErrors,
                        message: fileBlockingError.Description);
                }

                return fileBlockingError;
            }
        }

        var assembled = await _draftAssembler.AssembleStoredDraftAsync(
            request.SubmissionId,
            inventory,
            preloadedSingleDraft,
            resolvedSchema.Value,
            session.Value,
            actorContext,
            isFinalise: true,
            tolerateNormalisationFailure: false,
            cancellationToken: cancellationToken);

        if (assembled.IsFailure)
        {
            if (assembled.Error.ValidationErrors is { Count: > 0 })
            {
                ExecutionScope.Current?.SetAuditContext(
                    validationErrors: assembled.Error.ValidationErrors,
                    message: assembled.Error.Description);
            }
            else
            {
                instrumentation.DraftPayloadMissing(request.SubmissionId);
            }

            return assembled.Error;
        }

        var effectiveDraftPayload = assembled.Value.EffectivePayloadJson;
        var canonicalPayloadOverride = assembled.Value.CanonicalPayloadOverride;

        var evaluation = await evaluationService.EvaluateResolvedPayloadAsync(
            effectiveDraftPayload,
            resolvedSchema.Value,
            session.Value,
            WorkflowOperationKind.SubmissionFinalise,
            cancellationToken);

        if (evaluation.IsFailure)
        {
            return evaluation.Error;
        }

        var validationErrors = evaluation.Value.ValidationErrors;
        if (evaluation.Value.ShouldReject)
        {
            instrumentation.ValidationFailed(request.SubmissionId, validationErrors.Count);
            ExecutionScope.Current?.SetAuditContext(
                validationErrors: validationErrors,
                message: SubmissionMessages.FinalisationRejectedSummary(validationErrors.Count));

            return Error.Validation(ErrorCodes.SchemaContractViolation, errors: validationErrors);
        }

        var identifierEval = evaluation.Value.IdentifierEvaluation;
        if (!identifierEval.IsValid)
        {
            var reason = identifierEval.ValidationError?.Message
                         ?? identifierEval.FailureError?.Description
                         ?? identifierEval.FailureError?.Code
                         ?? SubmissionMessages.IdentifierInvalidFallback;
            instrumentation.InvalidIdentifier(request.SubmissionId, reason);
            if (identifierEval.ValidationError is not null)
            {
                ExecutionScope.Current?.SetAuditContext(validationErrors: [identifierEval.ValidationError]);
            }

            return identifierEval.FailureError ?? Error.Validation(ErrorCodes.PayloadInvalidIdentifier);
        }

        var effectiveVersion = resolvedSchemaMeta.Version;
        var effectiveSemVer = resolvedSchemaMeta.SemanticVersion;
        session.Value.RecordResolvedSchemaVersion(effectiveVersion, effectiveSemVer);

        var extractedIdentifier = identifierEval.Identifier;
        var auditIdentifier = evaluation.Value.AuditIdentifier;

        ExecutionScope.Current?.SetAuditContext(identifier: auditIdentifier);

        var groupProfile = contractGroupOptions.Value.ResolveProfile(resolvedSchemaMeta.Group);
        var validationPolicy = resolvedSchemaMeta.EffectiveValidationPolicy;
        var isCrossSubmissionEnabled = WorkflowStepActivationResolver.IsStepEnabled(
                CrossSubmissionEnrichmentWorkflowStep.Address,
                defaultEnabled: false,
                validationPolicy,
                validationOptions.Value,
                groupProfile) &&
            SubmissionDraftPolicyHelper.IsOperationPermittedForStep(
                validationPolicy,
                CrossSubmissionEnrichmentWorkflowStep.Address,
                WorkflowOperationKind.SubmissionFinalise);

        var promotion = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.PromoteToProcessed,
            () => infrastructure.PromoteAsync(
                new PromoteSubmissionCommand(
                    SubmissionId: session.Value.SubmissionId,
                    IdentifierType: extractedIdentifier?.Type,
                    IdentifierValue: extractedIdentifier?.Value,
                    SchemaName: session.Value.SchemaName,
                    SchemaVersion: effectiveVersion,
                    UpdateIdentifierIndex: isCrossSubmissionEnabled,
                    ResolvedSemanticVersion: effectiveSemVer,
                    OverridePayloadJson: canonicalPayloadOverride),
                cancellationToken),
            _ => new ProcessStepDetails(Summary: SubmissionMessages.PromotedMergedDraftSummary));

        if (promotion.IsFailure)
        {
            instrumentation.SubmissionPromotionFailed(request.SubmissionId, promotion.Error.Description ?? string.Empty);
            return promotion.Error;
        }

        var auditDetails = new Dictionary<string, string>
        {
            ["processedBlobUri"] = promotion.Value,
            ["resolvedSchemaVersion"] = effectiveVersion.ToString()
        };
        if (!string.IsNullOrWhiteSpace(effectiveSemVer))
        {
            auditDetails["resolvedSemanticVersion"] = effectiveSemVer;
        }

        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.Succeeded,
            httpStatus: 200,
            message: SubmissionMessages.SubmissionFinalisedAuditMessage,
            identifier: auditIdentifier,
            details: auditDetails);

        instrumentation.SubmissionFinalisedAndPromoted(
            session.Value.SubmissionId,
            extractedIdentifier?.Type ?? "none",
            extractedIdentifier?.Value ?? "unassigned",
            session.Value.SchemaName,
            effectiveVersion,
            promotion.Value);

        var finalisedNow = _timeProvider.GetUtcNow();
        var finalisedEvent = new SubmissionFinalisedEvent(
            SubmissionId: session.Value.SubmissionId,
            SchemaName: session.Value.SchemaName,
            SchemaVersion: effectiveVersion,
            SchemaGroup: session.Value.SchemaGroup,
            ProcessedBlobUri: promotion.Value);

        await DispatchOrEnqueueOutboxAsync(
            WorkflowOutboxEventTypes.SubmissionFinalised,
            finalisedEvent,
            session.Value.SubmissionId,
            finalisedNow,
            cancellationToken);

        if (submissionFileStore is not null)
        {
            var promotedEnvelopes = await submissionFileStore.ListEnvelopesAsync(session.Value.SubmissionId, cancellationToken);
            if (promotedEnvelopes.IsSuccess)
            {
                foreach (var rec in promotedEnvelopes.Value)
                {
                    var env = rec.Envelope;
                    if (env.Status == SubmissionFileStatus.Promoted && !string.IsNullOrWhiteSpace(env.ProcessedBlobName))
                    {
                        var filePromotedEvent = new FilePromotedEvent(
                            SubmissionId: session.Value.SubmissionId,
                            FileId: env.FileId,
                            ProcessedBlobName: env.ProcessedBlobName,
                            Sha256: env.OriginalSha256 ?? string.Empty,
                            ActualSizeBytes: env.EffectiveSizeBytes);

                        await DispatchOrEnqueueOutboxAsync(
                            WorkflowOutboxEventTypes.FilePromoted,
                            filePromotedEvent,
                            session.Value.SubmissionId,
                            finalisedNow,
                            cancellationToken);
                    }
                }
            }
        }

        return new FinaliseSubmissionResult(
            session.Value.SubmissionId,
            session.Value.SchemaName,
            effectiveVersion,
            SubmissionLifecycleState.Finalised,
            promotion.Value,
            finalisedNow,
            Identifier: extractedIdentifier?.Value,
            IdentifierType: extractedIdentifier?.Type,
            Issues: evaluation.Value.EffectiveIssues
        );
    }

    private async Task DispatchOrEnqueueOutboxAsync<TEvent>(
        string eventType,
        TEvent evt,
        Guid submissionId,
        DateTimeOffset utcNow,
        CancellationToken cancellationToken) where TEvent : EstateDataCollection.Application.Abstraction.IEvent
    {
        try
        {
            var dispatchResult = await pipelineDispatcher.DispatchEventAsync(evt, cancellationToken);
            if (dispatchResult is { IsFailure: true } && outboxStore is not null)
            {
                await outboxStore.EnqueueAsync(
                    WorkflowOutboxEntry.CreatePending(
                        eventType,
                        JsonSerializer.Serialize(evt),
                        utcNow,
                        submissionId,
                        dispatchResult.Error.Description ?? dispatchResult.Error.Code),
                    cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException && outboxStore is not null)
        {
            await outboxStore.EnqueueAsync(
                WorkflowOutboxEntry.CreatePending(
                    eventType,
                    JsonSerializer.Serialize(evt),
                    utcNow,
                    submissionId,
                    ex.Message),
                cancellationToken);
        }
    }
}
