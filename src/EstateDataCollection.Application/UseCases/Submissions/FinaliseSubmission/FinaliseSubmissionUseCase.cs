using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Files;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Organisations;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Engine.Resolvers;
using EstateDataCollection.Application.Workflow.Events;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Application.Workflow.Steps;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Files;
using EstateDataCollection.Domain.Submission;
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
    IActorContext? actorContext = null
) : IUseCase<FinaliseSubmissionResult, FinaliseSubmissionRequest>
{
    public async Task<Result<FinaliseSubmissionResult>> ExecuteAsync(FinaliseSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        instrumentation.FinalisingSubmission(request.SubmissionId);

        var session = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.GetSession,
            () => infrastructure.GetSessionAsync(request.SubmissionId, cancellationToken),
            loaded => new ProcessStepDetails(
                Summary: loaded.IsFinalised ? SubmissionMessages.SessionAlreadyFinalised : SubmissionMessages.DraftSessionLoaded));

        if (session.IsFailure)
        {
            instrumentation.SubmissionNotFound(request.SubmissionId);
            return session.Error;
        }

        ExecutionScope.Current?.SetSubmissionContext(
            session.Value,
            evaluationService.BuildAuditIdentifier(session.Value));

        var ownershipCheck = SubmissionOwnershipGuard.Authorise(session.Value, actorContext);
        if (ownershipCheck.IsFailure)
        {
            return ownershipCheck.Error;
        }

        if (session.Value.IsFinalised)
        {
            instrumentation.SubmissionAlreadyFinalised(request.SubmissionId);
            return Error.Forbidden(ErrorCodes.SubmissionAlreadyFinalised);
        }

        var inventory = await evaluationService.LoadDraftInventoryAsync(request.SubmissionId, cancellationToken);
        var draftPayload = await evaluationService.AssembleStoredDraftAsync(request.SubmissionId, inventory, cancellationToken);

        if (draftPayload.IsFailure)
        {
            instrumentation.DraftPayloadMissing(request.SubmissionId);
            return draftPayload.Error;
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

        var evaluation = await evaluationService.EvaluateResolvedPayloadAsync(
            draftPayload.Value,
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
            IsOperationPermittedForStep(
                validationPolicy,
                CrossSubmissionEnrichmentWorkflowStep.Address,
                WorkflowOperationKind.SubmissionFinalise);

        var promotion = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.PromoteToProcessed,
            () => !string.IsNullOrWhiteSpace(effectiveSemVer)
                ? infrastructure.PromoteToProcessedAsync(
                    session.Value.SubmissionId,
                    extractedIdentifier?.Type,
                    extractedIdentifier?.Value,
                    session.Value.SchemaName,
                    effectiveVersion,
                    isCrossSubmissionEnabled,
                    effectiveSemVer,
                    cancellationToken)
                : isCrossSubmissionEnabled
                    ? infrastructure.PromoteToProcessedAsync(
                        session.Value.SubmissionId,
                        extractedIdentifier?.Type,
                        extractedIdentifier?.Value,
                        session.Value.SchemaName,
                        effectiveVersion,
                        updateIdentifierIndex: true,
                        cancellationToken)
                    : infrastructure.PromoteToProcessedAsync(
                        session.Value.SubmissionId,
                        extractedIdentifier?.Type,
                        extractedIdentifier?.Value,
                        session.Value.SchemaName,
                        effectiveVersion,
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

        await pipelineDispatcher.DispatchEventAsync(
            new SubmissionFinalisedEvent(
                SubmissionId: session.Value.SubmissionId,
                SchemaName: session.Value.SchemaName,
                SchemaVersion: effectiveVersion,
                SchemaGroup: session.Value.SchemaGroup,
                ProcessedBlobUri: promotion.Value),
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
                        await pipelineDispatcher.DispatchEventAsync(
                            new FilePromotedEvent(
                                SubmissionId: session.Value.SubmissionId,
                                FileId: env.FileId,
                                ProcessedBlobName: env.ProcessedBlobName,
                                Sha256: env.OriginalSha256 ?? string.Empty,
                                ActualSizeBytes: env.EffectiveSizeBytes),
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
            DateTimeOffset.UtcNow,
            Identifier: extractedIdentifier?.Value,
            IdentifierType: extractedIdentifier?.Type,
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
}
