using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Files;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Submissions;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Helpers;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.UseCases.Submissions.GetSubmissionStatus;

public class GetSubmissionStatusUseCase(
    ISubmissionInfrastructure infrastructure,
    ISubmissionEvaluationService evaluationService,
    GetSubmissionStatusUseCaseInstrumentation instrumentation,
    ISubmissionFileReadinessEvaluator? fileReadinessEvaluator = null,
    IActorContext? actorContext = null,
    IContractDialectRegistry? dialectRegistry = null
) : IUseCase<GetSubmissionStatusResult, GetSubmissionStatusRequest>
{
    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;
    public async Task<Result<GetSubmissionStatusResult>> ExecuteAsync(
        GetSubmissionStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        instrumentation.CheckingSubmissionStatus(request.SubmissionId);

        var sessionResult = await ExecutionScope.GetOrLoadAsync(
            request.SubmissionId,
            infrastructure,
            evaluationService,
            cancellationToken,
            useFinalisedLabel: true);

        if (sessionResult.IsFailure)
        {
            instrumentation.SubmissionNotFound(request.SubmissionId);
            return sessionResult.Error;
        }

        var session = sessionResult.Value;

        if (session.IsFinalised)
        {
            var summaryResult = await infrastructure.GetDraftSummaryAsync(request.SubmissionId, cancellationToken);
            var finalisedDraftCount = summaryResult is { IsSuccess: true } ? summaryResult.Value.Count : 0;
            var finalisedLastDraftAtUtc = summaryResult is { IsSuccess: true } ? summaryResult.Value.LastDraftAtUtc : null;

            var finalisedFileReadiness = await EvaluateFileReadinessBestEffortAsync(
                session,
                schemaMetadata: null,
                cancellationToken);

            var finalisedGuidance = SubmissionNextStepsBuilder.Build(
                session.SubmissionId,
                isFinalised: true,
                finalisedAtUtc: session.FinalisedAtUtc,
                hasDraftPayload: false,
                draftCount: finalisedDraftCount,
                pendingErrors: []);

            ExecutionScope.Current?.SetAuditOutcome(
                outcomeStatus: SubmissionAuditOutcomeStatus.Finalised,
                httpStatus: 200,
                message: finalisedGuidance.Summary,
                identifier: evaluationService.BuildAuditIdentifier(session));

            instrumentation.SubmissionStatusChecked(
                session.SubmissionId,
                nameof(SubmissionLifecycleState.Finalised),
                isReadyToFinalise: false,
                pendingErrorCount: 0);

            return new GetSubmissionStatusResult(
                SubmissionId: session.SubmissionId,
                Status: SubmissionLifecycleState.Finalised,
                SchemaName: session.SchemaName,
                SchemaVersion: session.EffectiveSchemaVersion,
                CreatedAtUtc: session.CreatedAtUtc,
                FinalisedAtUtc: session.FinalisedAtUtc,
                HasDraftPayload: false,
                IsReadyToFinalise: false,
                PendingErrors: [],
                Identifier: session.IdentifierValue,
                IdentifierType: session.IdentifierType,
                DraftCount: finalisedDraftCount,
                LastDraftAtUtc: finalisedLastDraftAtUtc,
                NextSteps: finalisedGuidance.NextSteps,
                Summary: finalisedGuidance.Summary,
                Issues: ValidationIssuesHelper.EmptyIssues,
                FilesSummary: finalisedFileReadiness?.Summary);
        }

        var inventory = await evaluationService.LoadDraftInventoryAsync(request.SubmissionId, cancellationToken);

        Result<string>? preloadedSingleDraft = null;
        if (inventory.Count == 0)
        {
            preloadedSingleDraft = await evaluationService.AssembleStoredDraftAsync(
                request.SubmissionId,
                inventory,
                cancellationToken);

            if (preloadedSingleDraft.IsFailure)
            {
                if (evaluationService.IsMissingDraftError(preloadedSingleDraft.Error))
                {
                    var noDraftFileReadiness = await EvaluateFileReadinessBestEffortAsync(
                        session,
                        schemaMetadata: null,
                        cancellationToken);

                    var missingDraftErrors = new List<ValidationError>
                    {
                        new("$", SubmissionMessages.NoDraftPayloadUploadedYet)
                    };
                    if (noDraftFileReadiness is { BlockingErrors.Count: > 0 })
                    {
                        missingDraftErrors.AddRange(noDraftFileReadiness.BlockingErrors);
                    }

                    var emptyGuidance = SubmissionNextStepsBuilder.Build(
                        session.SubmissionId,
                        isFinalised: false,
                        finalisedAtUtc: null,
                        hasDraftPayload: false,
                        draftCount: 0,
                        pendingErrors: missingDraftErrors);

                    var emptyNextSteps = MergeNextSteps(emptyGuidance.NextSteps, noDraftFileReadiness?.RecommendedNextSteps);

                    ExecutionScope.Current?.SetAuditOutcome(
                        outcomeStatus: SubmissionAuditOutcomeStatus.DraftAwaitingPayload,
                        httpStatus: 200,
                        message: emptyGuidance.Summary,
                        validationErrors: missingDraftErrors);

                    instrumentation.SubmissionStatusChecked(
                        session.SubmissionId,
                        nameof(SubmissionLifecycleState.Draft),
                        isReadyToFinalise: false,
                        pendingErrorCount: missingDraftErrors.Count);

                    return new GetSubmissionStatusResult(
                        SubmissionId: session.SubmissionId,
                        Status: SubmissionLifecycleState.Draft,
                        SchemaName: session.SchemaName,
                        SchemaVersion: session.EffectiveSchemaVersion,
                        CreatedAtUtc: session.CreatedAtUtc,
                        FinalisedAtUtc: null,
                        HasDraftPayload: false,
                        IsReadyToFinalise: false,
                        PendingErrors: missingDraftErrors,
                        Identifier: session.IdentifierValue,
                        IdentifierType: session.IdentifierType,
                        DraftCount: 0,
                        LastDraftAtUtc: null,
                        NextSteps: emptyNextSteps,
                        Summary: emptyGuidance.Summary,
                        Issues: ValidationIssuesHelper.GroupBySeverity(missingDraftErrors),
                        FilesSummary: noDraftFileReadiness?.Summary);
                }

                return preloadedSingleDraft.Error;
            }
        }

        var resolvedSchemaResult = await evaluationService.ResolveSchemaForSessionAsync(session, cancellationToken);
        if (resolvedSchemaResult.IsFailure)
        {
            return resolvedSchemaResult.Error;
        }

        var resolvedSchema = resolvedSchemaResult.Value;
        var policy = resolvedSchema.Metadata.EffectiveValidationPolicy;
        var policyProvider = SubmissionDraftPolicyHelper.ResolvePolicyProvider(_dialectRegistry, resolvedSchema);
        var keyedMergeRules = SubmissionDraftPolicyHelper.ResolveKeyedMergeRules(policy, policyProvider, resolvedSchema);

        var draftPayload = preloadedSingleDraft
            ?? (keyedMergeRules is { Count: > 0 }
                ? await evaluationService.AssembleStoredDraftAsync(request.SubmissionId, inventory, keyedMergeRules, cancellationToken)
                : await evaluationService.AssembleStoredDraftAsync(request.SubmissionId, inventory, cancellationToken));

        if (draftPayload.IsFailure)
        {
            return draftPayload.Error;
        }

        var effectiveDraftPayload = draftPayload.Value;
        var serverEnvelopePolicy = SubmissionDraftPolicyHelper.ResolveServerEnvelopePolicy(policy, policyProvider, resolvedSchema);
        if (serverEnvelopePolicy is not null)
        {
            var normalised = ServerEnvelopeNormaliser.Normalise(
                effectiveDraftPayload,
                serverEnvelopePolicy,
                session,
                resolvedSchema,
                actorContext,
                isFinalise: false,
                extraTokens: policyProvider?.GetServerBindingTokens(resolvedSchema));
            if (normalised.IsSuccess)
            {
                effectiveDraftPayload = normalised.Value;
            }
        }

        var effectiveDraftCount = Math.Max(1, inventory.Count);
        var evaluationResult = await evaluationService.EvaluateResolvedPayloadAsync(
            effectiveDraftPayload,
            resolvedSchema,
            session,
            WorkflowOperationKind.SubmissionStatus,
            cancellationToken);

        if (evaluationResult.IsFailure)
        {
            return evaluationResult.Error;
        }

        var evaluation = evaluationResult.Value;
        ExecutionScope.Current?.SetResolvedSchema(
            evaluation.Schema.Metadata.Version,
            evaluation.Schema.Metadata.SemanticVersion);

        var draftFileReadiness = await EvaluateFileReadinessBestEffortAsync(
            session,
            evaluation.Schema.Metadata,
            cancellationToken);

        var combinedPendingErrors = draftFileReadiness is { BlockingErrors.Count: > 0 }
            ? evaluation.ValidationErrors.Concat(draftFileReadiness.BlockingErrors).ToArray()
            : evaluation.ValidationErrors;

        var combinedIssues = draftFileReadiness is { BlockingErrors.Count: > 0 }
            ? MergeIssues(evaluation.EffectiveIssues, draftFileReadiness.BlockingErrors)
            : evaluation.EffectiveIssues;

        var isReadyToFinalise = combinedPendingErrors.Count == 0 &&
                                (draftFileReadiness?.Summary.IsReadyForFinalisation ?? true);
        var resolvedIdentifier = evaluation.IdentifierEvaluation.Identifier?.Value ?? session.IdentifierValue;
        var resolvedIdentifierType = evaluation.IdentifierEvaluation.Identifier?.Type ?? session.IdentifierType;

        var draftGuidance = SubmissionNextStepsBuilder.Build(
            session.SubmissionId,
            isFinalised: false,
            finalisedAtUtc: null,
            hasDraftPayload: true,
            draftCount: effectiveDraftCount,
            pendingErrors: combinedPendingErrors);

        var draftNextSteps = MergeNextSteps(draftGuidance.NextSteps, draftFileReadiness?.RecommendedNextSteps);

        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: isReadyToFinalise
                ? SubmissionAuditOutcomeStatus.ReadyToFinalise
                : SubmissionAuditOutcomeStatus.DraftPendingErrors,
            httpStatus: 200,
            message: draftGuidance.Summary,
            validationErrors: combinedPendingErrors,
            identifier: evaluation.AuditIdentifier);

        instrumentation.SubmissionStatusChecked(
            session.SubmissionId,
            nameof(SubmissionLifecycleState.Draft),
            isReadyToFinalise,
            combinedPendingErrors.Count);

        return new GetSubmissionStatusResult(
            SubmissionId: session.SubmissionId,
            Status: SubmissionLifecycleState.Draft,
            SchemaName: session.SchemaName,
            SchemaVersion: session.EffectiveSchemaVersion,
            CreatedAtUtc: session.CreatedAtUtc,
            FinalisedAtUtc: null,
            HasDraftPayload: true,
            IsReadyToFinalise: isReadyToFinalise,
            PendingErrors: combinedPendingErrors,
            Identifier: resolvedIdentifier,
            IdentifierType: resolvedIdentifierType,
            DraftCount: effectiveDraftCount,
            LastDraftAtUtc: inventory.LastDraftAtUtc,
            NextSteps: draftNextSteps,
            Summary: draftGuidance.Summary,
            Issues: combinedIssues,
            FilesSummary: draftFileReadiness?.Summary);
    }

    private async Task<SubmissionFileReadinessReport?> EvaluateFileReadinessBestEffortAsync(
        SubmissionSession session,
        SchemaMetadata? schemaMetadata,
        CancellationToken cancellationToken)
    {
        if (fileReadinessEvaluator is null)
        {
            return null;
        }

        var resolvedMeta = schemaMetadata;
        if (resolvedMeta is null)
        {
            var resolved = await evaluationService.ResolveSchemaForSessionAsync(session, cancellationToken);
            if (resolved is { IsSuccess: true, Value: not null })
            {
                resolvedMeta = resolved.Value.Metadata;
            }
        }

        var readiness = await fileReadinessEvaluator.EvaluateAsync(session, resolvedMeta, cancellationToken);
        return readiness is { IsSuccess: true } ? readiness.Value : null;
    }

    private static IReadOnlyList<string> MergeNextSteps(
        IReadOnlyList<string> baseSteps,
        IReadOnlyList<string>? fileSteps)
    {
        if (fileSteps is not { Count: > 0 })
        {
            return baseSteps;
        }

        var merged = new List<string>(baseSteps.Count + fileSteps.Count);
        merged.AddRange(baseSteps);
        foreach (var step in fileSteps)
        {
            if (!merged.Contains(step, StringComparer.Ordinal))
            {
                merged.Add(step);
            }
        }

        return merged;
    }

    private static IReadOnlyDictionary<RuleSeverity, IReadOnlyList<ValidationError>> MergeIssues(
        IReadOnlyDictionary<RuleSeverity, IReadOnlyList<ValidationError>> existing,
        IReadOnlyList<ValidationError> fileBlockingErrors)
    {
        var all = new List<ValidationError>();
        foreach (var list in existing.Values)
        {
            all.AddRange(list);
        }

        all.AddRange(fileBlockingErrors);
        return ValidationIssuesHelper.GroupBySeverity(all);
    }
}
