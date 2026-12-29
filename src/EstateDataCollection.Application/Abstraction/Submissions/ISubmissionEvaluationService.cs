using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Models.Submissions;
using EstateDataCollection.Application.Models.Validation;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Markers;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;

namespace EstateDataCollection.Application.Abstraction.Submissions;

public interface ISubmissionEvaluationService : IApplication
{
    Task<SubmissionDraftInventory> LoadDraftInventoryAsync(
        Guid submissionId,
        CancellationToken cancellationToken = default);

    Task<Result<string>> AssembleStoredDraftAsync(
        Guid submissionId,
        SubmissionDraftInventory inventory,
        CancellationToken cancellationToken = default);

    Task<Result<string>> AssembleStoredDraftAsync(
        Guid submissionId,
        SubmissionDraftInventory inventory,
        DraftMergeStrategy mergeStrategy,
        CancellationToken cancellationToken = default)
    {
        return AssembleStoredDraftAsync(submissionId, inventory, cancellationToken);
    }

    Task<Result<string>> AssembleStoredDraftAsync(
        Guid submissionId,
        SubmissionDraftInventory inventory,
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules,
        CancellationToken cancellationToken = default)
    {
        return keyedArrayRules is { Count: > 0 }
            ? AssembleStoredDraftAsync(submissionId, inventory, DraftMergeStrategy.KeyedArray, cancellationToken)
            : AssembleStoredDraftAsync(submissionId, inventory, cancellationToken);
    }

    Task<string?> TryAssembleDraftForDetailAsync(
        SubmissionSession session,
        SubmissionDraftInventory inventory,
        CancellationToken cancellationToken = default);

    Result<SubmissionCandidateDraft> AssembleCandidateDraft(
        SubmissionDraftInventory existingDrafts,
        string incomingPayload);

    Result<SubmissionCandidateDraft> AssembleCandidateDraft(
        SubmissionDraftInventory existingDrafts,
        string incomingPayload,
        DraftMergeStrategy mergeStrategy)
    {
        return AssembleCandidateDraft(existingDrafts, incomingPayload);
    }

    Result<SubmissionCandidateDraft> AssembleCandidateDraft(
        SubmissionDraftInventory existingDrafts,
        string incomingPayload,
        IReadOnlyList<KeyedArrayMergeRule>? keyedArrayRules)
    {
        return keyedArrayRules is { Count: > 0 }
            ? AssembleCandidateDraft(existingDrafts, incomingPayload, DraftMergeStrategy.KeyedArray)
            : AssembleCandidateDraft(existingDrafts, incomingPayload);
    }

    Task<Result<ResolvedSchema>> ResolveSchemaAsync(
        string schemaName,
        int schemaVersion,
        CancellationToken cancellationToken = default);

    Task<Result<ResolvedSchema>> ResolveSchemaForSessionAsync(
        SubmissionSession session,
        CancellationToken cancellationToken = default)
    {
        return ResolveSchemaAsync(session.SchemaName, session.SchemaVersion, cancellationToken);
    }

    Task<Result<PayloadEvaluationResult>> EvaluateResolvedPayloadAsync(
        string rawPayloadJson,
        ResolvedSchema schema,
        SubmissionSession session,
        bool isDraftUpdate,
        CancellationToken cancellationToken = default);

    Task<Result<PayloadEvaluationResult>> EvaluateResolvedPayloadAsync(
        string rawPayloadJson,
        ResolvedSchema schema,
        SubmissionSession session,
        WorkflowOperationKind operationKind,
        CancellationToken cancellationToken = default)
    {
        return EvaluateResolvedPayloadAsync(
            rawPayloadJson,
            schema,
            session,
            operationKind == WorkflowOperationKind.SubmissionDraft,
            cancellationToken);
    }

    Task<Result<PayloadEvaluationResult>> EvaluatePayloadAsync(
        string rawPayloadJson,
        SubmissionSession session,
        bool isDraftUpdate,
        CancellationToken cancellationToken = default);

    Task<Result<PayloadEvaluationResult>> EvaluatePayloadAsync(
        string rawPayloadJson,
        SubmissionSession session,
        WorkflowOperationKind operationKind,
        CancellationToken cancellationToken = default)
    {
        return EvaluatePayloadAsync(
            rawPayloadJson,
            session,
            operationKind == WorkflowOperationKind.SubmissionDraft,
            cancellationToken);
    }

    bool IsMissingDraftError(Error error);

    SubmissionAuditIdentifier? BuildAuditIdentifier(
        SubmissionSession session,
        SubmissionIdentifier? extractedIdentifier = null);
}
