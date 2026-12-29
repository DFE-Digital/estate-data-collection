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
        var dialect = _dialectRegistry.ResolveResolvedSchema(schema.Value);
        var policyProvider = dialect.AsCapability<IDialectPolicyProvider>();
        var keyedMergeRules = ResolveKeyedMergeRules(policy, policyProvider, schema.Value);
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

        var serverEnvelopePolicy = policy.ServerEnvelope ?? policyProvider?.GetDefaultServerEnvelopePolicy(schema.Value);
        if (serverEnvelopePolicy is not null)
        {
            var normalised = ServerEnvelopeNormaliser.Normalise(
                payloadToEvaluate,
                serverEnvelopePolicy,
                session.Value,
                schema.Value,
                actorContext,
                isFinalise: false,
                extraTokens: policyProvider?.GetServerBindingTokens(schema.Value));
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

        var chunkPayloadToSave = serverEnvelopePolicy is not null && inventory.Count == 0
            ? payloadToEvaluate
            : request.Payload;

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
            IsOperationPermittedForStep(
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
                PayloadPath: $"{request.SubmissionId}/draft.json");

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

    private static bool IsOperationPermittedForStep(
        Domain.Schema.SchemaValidationPolicy policy,
        string stepAddress,
        WorkflowOperationKind operationKind)
    {
        if (!policy.TryGetStepPolicy(stepAddress, out var stepPolicy) ||
            stepPolicy?.Operations is not { Count: > 0 } allowedOperations)
        {
            return true;
        }

        var operationName = operationKind.ToString();
        return allowedOperations.Any(op => string.Equals(op, operationName, StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<KeyedArrayMergeRule>? ResolveKeyedMergeRules(
        SchemaValidationPolicy policy,
        IDialectPolicyProvider? policyProvider,
        Models.Schemas.ResolvedSchema schema)
    {
        if (policy.KeyedArrayMergeRules is { Count: > 0 } explicitRules)
        {
            return explicitRules;
        }

        if (policy.DraftMergeStrategy != DraftMergeStrategy.Rfc7396)
        {
            var dialectRules = policyProvider?.GetDefaultKeyedArrayMergeRules(schema);
            if (dialectRules is { Count: > 0 })
            {
                return dialectRules;
            }
        }

        return null;
    }
}
