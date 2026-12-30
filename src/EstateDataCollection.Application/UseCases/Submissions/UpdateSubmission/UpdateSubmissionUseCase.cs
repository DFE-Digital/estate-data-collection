using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Dialects.Capabilities;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Submissions;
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
    IContractDialectRegistry? dialectRegistry = null
) : IUseCase<UpdateSubmissionResult, UpdateSubmissionRequest>
{
    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;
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

        var policy = schema.Value.Metadata.EffectiveValidationPolicy;
        var policyProvider = SubmissionDraftPolicyHelper.ResolvePolicyProvider(_dialectRegistry, schema.Value);
        var keyedMergeRules = SubmissionDraftPolicyHelper.ResolveKeyedMergeRules(policy, policyProvider, schema.Value);
        var inventory = await evaluationService.LoadDraftInventoryAsync(request.SubmissionId, cancellationToken);
        var candidateResult = keyedMergeRules is { Count: > 0 }
            ? evaluationService.AssembleCandidateDraft(inventory, request.Payload, keyedMergeRules)
            : evaluationService.AssembleCandidateDraft(inventory, request.Payload);
        if (candidateResult.IsFailure)
        {
            return candidateResult.Error;
        }

        var draftCountAfterSave = candidateResult.Value.DraftCountAfterSave;
        var payloadToEvaluate = candidateResult.Value.MergedPayloadJson;

        var serverEnvelopePolicy = SubmissionDraftPolicyHelper.ResolveServerEnvelopePolicy(policy, policyProvider, schema.Value);
        var extraServerTokens = policyProvider?.GetServerBindingTokens(schema.Value);
        if (serverEnvelopePolicy is not null)
        {
            var normalised = ServerEnvelopeNormaliser.Normalise(
                payloadToEvaluate,
                serverEnvelopePolicy,
                session.Value,
                schema.Value,
                actorContext,
                isFinalise: false,
                extraTokens: extraServerTokens);
            if (normalised.IsFailure)
            {
                ExecutionScope.Current?.SetAuditContext(
                    validationErrors: normalised.Error.ValidationErrors,
                    message: normalised.Error.Description);
                return normalised.Error;
            }

            payloadToEvaluate = normalised.Value;
        }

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

        var chunkPayloadToSave = serverEnvelopePolicy is null
            ? request.Payload
            : inventory.Count == 0
                ? payloadToEvaluate
                : ServerEnvelopeNormaliser.SanitiseChunkForPersistence(
                    request.Payload,
                    serverEnvelopePolicy,
                    session.Value,
                    schema.Value,
                    actorContext,
                    extraTokens: extraServerTokens);

        // Pass pre-merged snapshot on ExecutionScope so BlobSubmissionInfrastructure avoids re-merging all K+1 chunks.
        if (ExecutionScope.Current is { } activeScope &&
            (serverEnvelopePolicy is null || inventory.Count == 0))
        {
            activeScope.SetExtension(new PrecomputedDraftSnapshot(
                request.SubmissionId,
                chunkPayloadToSave,
                payloadToEvaluate));
        }

        var save = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.SaveDraftPayload,
            () => keyedMergeRules is { Count: > 0 }
                ? infrastructure.SaveDraftPayloadAsync(request.SubmissionId, chunkPayloadToSave, keyedMergeRules, cancellationToken)
                : infrastructure.SaveDraftPayloadAsync(request.SubmissionId, chunkPayloadToSave, cancellationToken),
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

        if (isCrossSubmissionEnabled &&
            evaluation.Value.IdentifierEvaluation.Identifier is { } extractedId &&
            !string.IsNullOrWhiteSpace(extractedId.Value))
        {
            var indexEntry = new IdentifierIndexEntry(
                SubmissionId: request.SubmissionId,
                SchemaName: session.Value.SchemaName,
                SchemaVersion: schema.Value.Metadata.Version,
                Status: SubmissionLifecycleState.Draft,
                UpdatedAtUtc: DateTimeOffset.UtcNow,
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
                instrumentation.IdentifierIndexUpsertFailed(
                    request.SubmissionId,
                    extractedId.Type,
                    extractedId.Value,
                    upsertResult.Error.Description ?? upsertResult.Error.Code);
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
            SavedAtUtc: DateTimeOffset.UtcNow,
            DraftCount: draftCountAfterSave,
            NextSteps: guidance.NextSteps,
            Summary: guidance.Summary,
            Issues: evaluation.Value.EffectiveIssues
        );
    }
}
