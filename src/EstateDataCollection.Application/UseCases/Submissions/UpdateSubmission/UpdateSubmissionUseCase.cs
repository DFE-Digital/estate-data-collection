using System.Text.Json;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Abstraction.Workflow;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Application.UseCases.Workflow.ProcessWorkflowOutbox;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Submissions;
using EstateDataCollection.Application.Workflow.Engine;
using EstateDataCollection.Application.Workflow.Engine.Resolvers;
using EstateDataCollection.Application.Workflow.Pipelines;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using EstateDataCollection.Domain.Workflow;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Submissions.UpdateSubmission;

public class UpdateSubmissionUseCase(
    ISubmissionInfrastructure infrastructure,
    ISubmissionEvaluationService evaluationService,
    IIdentifierIndexRepository identifierIndexRepository,
    IOptions<ValidationOptions> validationOptions,
    IOptions<ContractGroupOptions> contractGroupOptions,
    UpdateSubmissionUseCaseInstrumentation instrumentation,
    IActorContext? actorContext = null,
    IContractDialectRegistry? dialectRegistry = null,
    ISubmissionDraftAssembler? draftAssembler = null,
    ISubmissionRequestCache? requestCache = null,
    IWorkflowOutboxStore? outboxStore = null,
    TimeProvider? timeProvider = null
) : IUseCase<UpdateSubmissionResult, UpdateSubmissionRequest>
{
    private readonly ISubmissionDraftAssembler _draftAssembler =
        draftAssembler ?? new SubmissionDraftAssembler(evaluationService, dialectRegistry ?? ContractDialectRegistry.Default);
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    public async Task<Result<UpdateSubmissionResult>> ExecuteAsync(UpdateSubmissionRequest request, CancellationToken cancellationToken = default)
    {
        instrumentation.UpdatingDraftPayload(request.SubmissionId);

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

        var schema = await evaluationService.ResolveSchemaForSessionAsync(
            session.Value,
            cancellationToken);

        if (schema.IsFailure)
        {
            return schema.Error;
        }

        ExecutionScope.Current?.SetResolvedSchema(
            schema.Value.Metadata.Version,
            schema.Value.Metadata.SemanticVersion);

        if (schema.Value.Metadata.IsRetired)
        {
            return Error.Validation(
                ErrorCodes.SchemaRetired,
                new
                {
                    schema.Value.Metadata.Name,
                    schema.Value.Metadata.Version,
                    Message = SubmissionMessages.SchemaRetiredNoUpdates(schema.Value.Metadata.Name, schema.Value.Metadata.Version)
                });
        }

        var inventory = await evaluationService.LoadDraftInventoryAsync(request.SubmissionId, cancellationToken);
        var assembled = _draftAssembler.AssembleCandidateDraft(
            inventory,
            request.Payload,
            schema.Value,
            session.Value,
            actorContext);
        if (assembled.IsFailure)
        {
            ExecutionScope.Current?.SetAuditContext(
                validationErrors: assembled.Error.ValidationErrors,
                message: assembled.Error.Description);
            return assembled.Error;
        }

        var draftCountAfterSave = assembled.Value.DraftCountAfterSave;
        var payloadToEvaluate = assembled.Value.MergedPayloadJson;
        var keyedMergeRules = assembled.Value.KeyedMergeRules;
        var chunkPayloadToSave = assembled.Value.ChunkPayloadToSave;

        var evaluation = await evaluationService.EvaluateResolvedPayloadAsync(
            payloadToEvaluate,
            schema.Value,
            session.Value,
            WorkflowOperationKind.SubmissionDraft,
            cancellationToken);

        if (evaluation.IsFailure)
        {
            return evaluation.Error;
        }

        var errors = evaluation.Value.ValidationErrors;
        var auditIdentifier = evaluation.Value.AuditIdentifier;

        ExecutionScope.Current?.SetAuditContext(
            identifier: auditIdentifier,
            validationErrors: errors);

        // Pass pre-merged snapshot via explicit scoped request cache (and ExecutionScope fallback) so
        // BlobSubmissionInfrastructure avoids re-merging all K+1 chunks.
        if (assembled.Value.CanReusePrecomputedSnapshot)
        {
            var precomputed = new PrecomputedDraftSnapshot(
                request.SubmissionId,
                chunkPayloadToSave,
                payloadToEvaluate);
            requestCache?.SetPrecomputedSnapshot(precomputed);
            ExecutionScope.Current?.SetExtension(precomputed);
        }

        var save = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.SaveDraftPayload,
            () => infrastructure.SaveDraftAsync(
                new SaveDraftCommand(request.SubmissionId, chunkPayloadToSave, keyedMergeRules),
                cancellationToken),
            () => new ProcessStepDetails(
                ItemCount: draftCountAfterSave,
                Summary: SubmissionMessages.SavedDraftChunkSummary(draftCountAfterSave, chunkPayloadToSave.Length)));

        if (save.IsFailure)
        {
            instrumentation.DraftPayloadSaveFailed(request.SubmissionId, save.Error.Description ?? string.Empty);
            return save.Error;
        }

        var groupProfile = contractGroupOptions.Value.ResolveProfile(schema.Value.Metadata.Group);
        var validationPolicy = schema.Value.Metadata.EffectiveValidationPolicy;
        var isCrossSubmissionEnabled = WorkflowStepActivationResolver.IsStepEnabled(
                CrossSubmissionEnrichmentWorkflowStep.Address,
                defaultEnabled: false,
                validationPolicy,
                validationOptions.Value,
                groupProfile) &&
            SubmissionDraftPolicyHelper.IsOperationPermittedForStep(
                validationPolicy,
                CrossSubmissionEnrichmentWorkflowStep.Address,
                WorkflowOperationKind.SubmissionDraft);

        var now = _timeProvider.GetUtcNow();

        if (isCrossSubmissionEnabled &&
            evaluation.Value.IdentifierEvaluation.Identifier is { } extractedId &&
            !string.IsNullOrWhiteSpace(extractedId.Value))
        {
            var indexEntry = new IdentifierIndexEntry(
                SubmissionId: request.SubmissionId,
                SchemaName: session.Value.SchemaName,
                SchemaVersion: schema.Value.Metadata.Version,
                Status: SubmissionLifecycleState.Draft,
                UpdatedAtUtc: now,
                PayloadPath: $"{request.SubmissionId}/draft.json",
                OwnerOrgKey: !string.IsNullOrWhiteSpace(session.Value.OwnerOrgKey)
                    ? session.Value.OwnerOrgKey
                    : actorContext?.OrganisationKey);

            var upsertResult = await identifierIndexRepository.UpsertEntryAsync(
                extractedId.Type,
                extractedId.Value,
                indexEntry,
                cancellationToken);
            if (upsertResult is { IsFailure: true })
            {
                var errMsg = upsertResult.Error.Description ?? upsertResult.Error.Code;
                instrumentation.IdentifierIndexUpsertFailed(
                    request.SubmissionId,
                    extractedId.Type,
                    extractedId.Value,
                    errMsg);

                if (outboxStore is not null)
                {
                    var outboxPayload = JsonSerializer.Serialize(new IdentifierIndexUpsertOutboxPayload(
                        extractedId.Type,
                        extractedId.Value,
                        indexEntry));
                    await outboxStore.EnqueueAsync(
                        WorkflowOutboxEntry.CreatePending(
                            WorkflowOutboxEventTypes.IdentifierIndexUpsert,
                            outboxPayload,
                            now,
                            request.SubmissionId,
                            errMsg),
                        cancellationToken);
                }
            }
        }

        var isValid = errors.Count == 0;

        if (!isValid)
        {
            instrumentation.DraftValidationFailed(request.SubmissionId, errors.Count);
        }

        var guidance = SubmissionNextStepsBuilder.Build(
            session.Value.SubmissionId,
            isFinalised: false,
            finalisedAtUtc: null,
            hasDraftPayload: true,
            draftCount: draftCountAfterSave,
            pendingErrors: errors);

        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: isValid
                ? SubmissionAuditOutcomeStatus.Succeeded
                : SubmissionAuditOutcomeStatus.SavedWithPendingErrors,
            httpStatus: 200,
            message: isValid
                ? SubmissionMessages.DraftSavedNoErrors(draftCountAfterSave)
                : SubmissionMessages.DraftSavedWithPendingErrors(draftCountAfterSave, errors.Count),
            validationErrors: errors,
            identifier: auditIdentifier);

        instrumentation.DraftPayloadSaved(request.SubmissionId, isValid, errors.Count);

        return new UpdateSubmissionResult(
            SubmissionId: request.SubmissionId,
            IsSuccessful: isValid,
            PendingErrors: errors,
            SavedAtUtc: now,
            DraftCount: draftCountAfterSave,
            NextSteps: guidance.NextSteps,
            Summary: guidance.Summary,
            Issues: evaluation.Value.EffectiveIssues
        );
    }
}
