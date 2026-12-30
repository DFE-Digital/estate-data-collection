using System.Text.Json;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Dialects;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation.Dialects;
using EstateDataCollection.Application.Validation.Submissions;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.UseCases.Submissions.GetSubmissionDetail;

public sealed class GetSubmissionDetailUseCase(
    ISubmissionInfrastructure submissionInfrastructure,
    ISubmissionQueryRepository queryRepository,
    ISubmissionAuditStore auditStore,
    ISubmissionEvaluationService evaluationService,
    ISubmissionFileStore? submissionFileStore = null,
    IContractDialectRegistry? dialectRegistry = null,
    IActorContext? actorContext = null
) : IUseCase<GetSubmissionDetailResult, GetSubmissionDetailRequest>
{
    private readonly IContractDialectRegistry _dialectRegistry = dialectRegistry ?? ContractDialectRegistry.Default;
    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true
    };

    public async Task<Result<GetSubmissionDetailResult>> ExecuteAsync(
        GetSubmissionDetailRequest request,
        CancellationToken cancellationToken = default)
    {
        var sessionResult = await submissionInfrastructure.GetSessionAsync(request.SubmissionId, cancellationToken);
        if (sessionResult.IsFailure)
        {
            return sessionResult.Error;
        }

        var session = sessionResult.Value;
        var rawSessionJson = JsonSerializer.Serialize(session, PrettyJsonOptions);

        var inventory = await evaluationService.LoadDraftInventoryAsync(request.SubmissionId, cancellationToken);

        Result<ResolvedSchema>? schemaResult = null;
        IReadOnlyList<KeyedArrayMergeRule>? keyedMergeRules = null;
        ServerEnvelopePolicy? serverEnvelopePolicy = null;
        IReadOnlyDictionary<string, string?>? extraServerTokens = null;

        if (!session.IsFinalised || inventory.Count > 1)
        {
            schemaResult = await evaluationService.ResolveSchemaForSessionAsync(session, cancellationToken);
            if (schemaResult.IsSuccess)
            {
                var policy = schemaResult.Value.Metadata.EffectiveValidationPolicy;
                var policyProvider = SubmissionDraftPolicyHelper.ResolvePolicyProvider(_dialectRegistry, schemaResult.Value);
                keyedMergeRules = SubmissionDraftPolicyHelper.ResolveKeyedMergeRules(policy, policyProvider, schemaResult.Value);
                serverEnvelopePolicy = SubmissionDraftPolicyHelper.ResolveServerEnvelopePolicy(policy, policyProvider, schemaResult.Value);
                extraServerTokens = policyProvider?.GetServerBindingTokens(schemaResult.Value);
            }
        }

        var mergedDraftPayload = keyedMergeRules is { Count: > 0 }
            ? await evaluationService.TryAssembleDraftForDetailAsync(session, inventory, keyedMergeRules, cancellationToken)
            : await evaluationService.TryAssembleDraftForDetailAsync(session, inventory, cancellationToken);

        SubmissionProcessedArtifact? processedArtifact = null;
        if (session.IsFinalised)
        {
            var processedResult = await queryRepository.GetProcessedArtefactAsync(session, cancellationToken);
            if (processedResult.IsSuccess)
            {
                processedArtifact = processedResult.Value;
            }
        }

        var auditResult = await auditStore.ListAsync(request.SubmissionId, cancellationToken);
        var auditEntries = auditResult is { IsSuccess: true, Value: not null }
            ? auditResult.Value
            : [];

        IReadOnlyList<SubmissionFileEnvelope> fileEnvelopes = [];
        if (submissionFileStore is not null)
        {
            var filesRes = await submissionFileStore.ListEnvelopesAsync(request.SubmissionId, cancellationToken);
            if (filesRes is { IsSuccess: true, Value: not null })
            {
                fileEnvelopes = filesRes.Value
                    .Select(r => r.Envelope)
                    .OrderByDescending(e => e.CreatedAtUtc)
                    .ToArray();
            }
        }

        var resolvedIdentifierType = session.IdentifierType;
        var resolvedIdentifierValue = session.IdentifierValue;
        var isReadyToFinalise = false;
        IReadOnlyList<ValidationError> pendingErrors = [];

        if (!session.IsFinalised)
        {
            if (string.IsNullOrWhiteSpace(mergedDraftPayload))
            {
                pendingErrors = [new ValidationError("$", SubmissionMessages.NoDraftPayloadUploadedYet)];
            }
            else
            {
                schemaResult ??= await evaluationService.ResolveSchemaForSessionAsync(
                    session,
                    cancellationToken);

                if (schemaResult.IsSuccess)
                {
                    var payloadToEvaluate = mergedDraftPayload;
                    if (serverEnvelopePolicy is not null)
                    {
                        var normalised = ServerEnvelopeNormaliser.Normalise(
                            payloadToEvaluate,
                            serverEnvelopePolicy,
                            session,
                            schemaResult.Value,
                            actorContext,
                            isFinalise: false,
                            extraTokens: extraServerTokens);
                        if (normalised.IsSuccess)
                        {
                            payloadToEvaluate = normalised.Value;
                        }
                    }

                    var evaluationResult = await evaluationService.EvaluateResolvedPayloadAsync(
                        payloadToEvaluate,
                        schemaResult.Value,
                        session,
                        WorkflowOperationKind.SubmissionStatus,
                        cancellationToken);

                    if (evaluationResult.IsSuccess)
                    {
                        var evaluation = evaluationResult.Value;
                        pendingErrors = evaluation.ValidationErrors;
                        isReadyToFinalise = pendingErrors.Count == 0;
                        resolvedIdentifierType ??= evaluation.IdentifierEvaluation.Identifier?.Type;
                        resolvedIdentifierValue ??= evaluation.IdentifierEvaluation.Identifier?.Value;
                    }
                    else
                    {
                        pendingErrors = [new ValidationError("$", evaluationResult.Error.Description ?? evaluationResult.Error.Code)];
                    }
                }
                else
                {
                    pendingErrors = [new ValidationError("$", schemaResult.Error.Description ?? schemaResult.Error.Code)];
                }
            }
        }

        var guidance = SubmissionNextStepsBuilder.Build(
            session.SubmissionId,
            session.IsFinalised,
            session.FinalisedAtUtc,
            hasDraftPayload: !session.IsFinalised && !string.IsNullOrWhiteSpace(mergedDraftPayload),
            draftCount: inventory.Count,
            pendingErrors: pendingErrors);

        return new GetSubmissionDetailResult(
            Session: session,
            RawSessionJson: rawSessionJson,
            DraftItems: inventory.Items,
            MergedDraftPayloadJson: mergedDraftPayload,
            ProcessedArtifact: processedArtifact,
            IsReadyToFinalise: isReadyToFinalise,
            PendingErrors: pendingErrors,
            NextSteps: guidance.NextSteps,
            NextStepsSummary: guidance.Summary,
            ResolvedIdentifierType: resolvedIdentifierType,
            ResolvedIdentifierValue: resolvedIdentifierValue,
            AuditEntries: auditEntries,
            FileEnvelopes: fileEnvelopes);
    }
}
