using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Submissions;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.UseCases.Submissions;

public sealed record AssembledCandidateDraft(
    string MergedPayloadJson,
    string ChunkPayloadToSave,
    int DraftCountAfterSave,
    IReadOnlyList<KeyedArrayMergeRule>? KeyedMergeRules,
    ServerEnvelopePolicy? ServerEnvelopePolicy,
    bool CanReusePrecomputedSnapshot);

public sealed record AssembledStoredDraft(
    string EffectivePayloadJson,
    string? CanonicalPayloadOverride,
    IReadOnlyList<KeyedArrayMergeRule>? KeyedMergeRules);

/// <summary>
/// Centralises dialect policy resolution, keyed-array draft merging, and <see cref="ServerEnvelopeNormaliser"/>
/// orchestration shared across <c>UpdateSubmissionUseCase</c>, <c>FinaliseSubmissionUseCase</c>, and
/// <c>GetSubmissionStatusUseCase</c> (ADR 0036).
/// </summary>
public interface ISubmissionDraftAssembler : IApplication
{
    Result<AssembledCandidateDraft> AssembleCandidateDraft(
        SubmissionDraftInventory inventory,
        string incomingPayloadJson,
        ResolvedSchema resolvedSchema,
        SubmissionSession session,
        IActorContext? actorContext);

    Task<Result<AssembledStoredDraft>> AssembleStoredDraftAsync(
        Guid submissionId,
        SubmissionDraftInventory inventory,
        Result<string>? preloadedSingleDraft,
        ResolvedSchema resolvedSchema,
        SubmissionSession session,
        IActorContext? actorContext,
        bool isFinalise,
        bool tolerateNormalisationFailure = false,
        CancellationToken cancellationToken = default);
}

public sealed class SubmissionDraftAssembler(
    ISubmissionEvaluationService evaluationService,
    IContractDialectRegistry? dialectRegistry = null
) : ISubmissionDraftAssembler
{
    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;

    public Result<AssembledCandidateDraft> AssembleCandidateDraft(
        SubmissionDraftInventory inventory,
        string incomingPayloadJson,
        ResolvedSchema resolvedSchema,
        SubmissionSession session,
        IActorContext? actorContext)
    {
        var policy = resolvedSchema.Metadata.EffectiveValidationPolicy;
        var policyProvider = SubmissionDraftPolicyHelper.ResolvePolicyProvider(_dialectRegistry, resolvedSchema);
        var keyedMergeRules = SubmissionDraftPolicyHelper.ResolveKeyedMergeRules(policy, policyProvider, resolvedSchema);

        var candidateResult = keyedMergeRules is { Count: > 0 }
            ? evaluationService.AssembleCandidateDraft(inventory, incomingPayloadJson, keyedMergeRules)
            : evaluationService.AssembleCandidateDraft(inventory, incomingPayloadJson);
        if (candidateResult.IsFailure)
        {
            return candidateResult.Error;
        }

        var mergedPayload = candidateResult.Value.MergedPayloadJson;
        var serverEnvelopePolicy = SubmissionDraftPolicyHelper.ResolveServerEnvelopePolicy(policy, policyProvider, resolvedSchema);
        var extraServerTokens = policyProvider?.GetServerBindingTokens(resolvedSchema);

        if (serverEnvelopePolicy is not null)
        {
            var normalised = ServerEnvelopeNormaliser.Normalise(
                mergedPayload,
                serverEnvelopePolicy,
                session,
                resolvedSchema,
                actorContext,
                isFinalise: false,
                extraTokens: extraServerTokens);
            if (normalised.IsFailure)
            {
                return normalised.Error;
            }

            mergedPayload = normalised.Value;
        }

        var chunkPayloadToSave = serverEnvelopePolicy is null
            ? incomingPayloadJson
            : inventory.Count == 0
                ? mergedPayload
                : ServerEnvelopeNormaliser.SanitiseChunkForPersistence(
                    incomingPayloadJson,
                    serverEnvelopePolicy,
                    session,
                    resolvedSchema,
                    actorContext,
                    extraTokens: extraServerTokens);

        return new AssembledCandidateDraft(
            MergedPayloadJson: mergedPayload,
            ChunkPayloadToSave: chunkPayloadToSave,
            DraftCountAfterSave: candidateResult.Value.DraftCountAfterSave,
            KeyedMergeRules: keyedMergeRules,
            ServerEnvelopePolicy: serverEnvelopePolicy,
            CanReusePrecomputedSnapshot: serverEnvelopePolicy is null || inventory.Count == 0);
    }

    public async Task<Result<AssembledStoredDraft>> AssembleStoredDraftAsync(
        Guid submissionId,
        SubmissionDraftInventory inventory,
        Result<string>? preloadedSingleDraft,
        ResolvedSchema resolvedSchema,
        SubmissionSession session,
        IActorContext? actorContext,
        bool isFinalise,
        bool tolerateNormalisationFailure = false,
        CancellationToken cancellationToken = default)
    {
        var policy = resolvedSchema.Metadata.EffectiveValidationPolicy;
        var policyProvider = SubmissionDraftPolicyHelper.ResolvePolicyProvider(_dialectRegistry, resolvedSchema);
        var keyedMergeRules = SubmissionDraftPolicyHelper.ResolveKeyedMergeRules(policy, policyProvider, resolvedSchema);

        var assembledDraft = preloadedSingleDraft
            ?? (keyedMergeRules is { Count: > 0 }
                ? await evaluationService.AssembleStoredDraftAsync(submissionId, inventory, keyedMergeRules, cancellationToken)
                : await evaluationService.AssembleStoredDraftAsync(submissionId, inventory, cancellationToken));

        if (assembledDraft.IsFailure)
        {
            return assembledDraft.Error;
        }

        var effectivePayload = assembledDraft.Value;
        string? canonicalOverride = keyedMergeRules is { Count: > 0 } ? effectivePayload : null;
        var serverEnvelopePolicy = SubmissionDraftPolicyHelper.ResolveServerEnvelopePolicy(policy, policyProvider, resolvedSchema);

        if (serverEnvelopePolicy is not null)
        {
            var normalised = ServerEnvelopeNormaliser.Normalise(
                effectivePayload,
                serverEnvelopePolicy,
                session,
                resolvedSchema,
                actorContext,
                isFinalise: isFinalise,
                extraTokens: policyProvider?.GetServerBindingTokens(resolvedSchema));

            if (normalised.IsFailure)
            {
                if (!tolerateNormalisationFailure)
                {
                    return normalised.Error;
                }
            }
            else
            {
                effectivePayload = normalised.Value;
                canonicalOverride = normalised.Value;
            }
        }

        return new AssembledStoredDraft(
            EffectivePayloadJson: effectivePayload,
            CanonicalPayloadOverride: canonicalOverride,
            KeyedMergeRules: keyedMergeRules);
    }
}
