using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Application.Validators.Workflow;
using EstateDataCollection.Application.Validators.Workflow.Steps;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Submissions.FinaliseSubmission;

public class FinaliseSubmissionUseCase(
    ISubmissionInfrastructure infrastructure,
    ISubmissionEvaluationService evaluationService,
    IOptions<ValidationOptions> validationOptions,
    IOptions<ContractGroupOptions> contractGroupOptions,
    FinaliseSubmissionUseCaseInstrumentation? instrumentation = null
) : IUseCase<FinaliseSubmissionResult, FinaliseSubmissionRequest>
{
    private readonly FinaliseSubmissionUseCaseInstrumentation _instrumentation =
        instrumentation ?? new FinaliseSubmissionUseCaseInstrumentation(NullLogger<FinaliseSubmissionUseCase>.Instance);
    private readonly ValidationOptions _validationOptions =
        (validationOptions ?? throw new ArgumentNullException(nameof(validationOptions))).Value;
    private readonly ContractGroupOptions _contractGroupOptions =
        (contractGroupOptions ?? throw new ArgumentNullException(nameof(contractGroupOptions))).Value;

    public async Task<Result<FinaliseSubmissionResult>> ExecuteAsync(FinaliseSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        _instrumentation.FinalisingSubmission(request.SubmissionId);

        var session = await SubmissionExecutionScope.StepAsync(
            SubmissionProcessCatalog.GetSession,
            () => infrastructure.GetSessionAsync(request.SubmissionId, cancellationToken),
            loaded => new ProcessStepDetails(
                Summary: loaded.IsFinalised ? SubmissionMessages.SessionAlreadyFinalised : SubmissionMessages.DraftSessionLoaded));

        if (session.IsFailure)
        {
            _instrumentation.SubmissionNotFound(request.SubmissionId);
            return session.Error;
        }

        SubmissionExecutionScope.Current?.SetSubmissionContext(
            session.Value,
            evaluationService.BuildAuditIdentifier(session.Value));

        if (session.Value.IsFinalised)
        {
            _instrumentation.SubmissionAlreadyFinalised(request.SubmissionId);
            return Error.Forbidden(ErrorCodes.SubmissionAlreadyFinalised);
        }

        var inventory = await evaluationService.LoadDraftInventoryAsync(request.SubmissionId, cancellationToken);
        var draftPayload = await evaluationService.AssembleStoredDraftAsync(request.SubmissionId, inventory, cancellationToken);

        if (draftPayload.IsFailure)
        {
            _instrumentation.DraftPayloadMissing(request.SubmissionId);
            return draftPayload.Error;
        }

        var evaluation = await evaluationService.EvaluatePayloadAsync(
            draftPayload.Value,
            session.Value,
            isDraftUpdate: false,
            cancellationToken);

        if (evaluation.IsFailure)
        {
            return evaluation.Error;
        }

        var resolvedSchemaMeta = evaluation.Value.Schema.Metadata;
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

        var validationErrors = evaluation.Value.ValidationErrors;
        if (validationErrors.Count > 0)
        {
            _instrumentation.ValidationFailed(request.SubmissionId, validationErrors.Count);
            SubmissionExecutionScope.Current?.SetAuditContext(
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
            _instrumentation.InvalidIdentifier(request.SubmissionId, reason);
            if (identifierEval.ValidationError is not null)
            {
                SubmissionExecutionScope.Current?.SetAuditContext(validationErrors: [identifierEval.ValidationError]);
            }

            return identifierEval.FailureError ?? Error.Validation(ErrorCodes.PayloadInvalidIdentifier);
        }

        var effectiveVersion = resolvedSchemaMeta.Version;
        var effectiveSemVer = resolvedSchemaMeta.SemanticVersion;
        session.Value.RecordResolvedSchemaVersion(effectiveVersion, effectiveSemVer);

        var extractedIdentifier = identifierEval.Identifier;
        var auditIdentifier = evaluation.Value.AuditIdentifier;

        SubmissionExecutionScope.Current?.SetAuditContext(identifier: auditIdentifier);

        var groupProfile = _contractGroupOptions.ResolveProfile(resolvedSchemaMeta.Group);
        var isCrossSubmissionEnabled = WorkflowStepActivationResolver.IsStepEnabled(
            CrossSubmissionEnrichmentWorkflowStep.Address,
            defaultEnabled: false,
            resolvedSchemaMeta.EffectiveValidationPolicy,
            _validationOptions,
            groupProfile);

        var promotion = await SubmissionExecutionScope.StepAsync(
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
            _instrumentation.SubmissionPromotionFailed(request.SubmissionId, promotion.Error.Description ?? string.Empty);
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

        SubmissionExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.Succeeded,
            httpStatus: 200,
            message: SubmissionMessages.SubmissionFinalisedAuditMessage,
            identifier: auditIdentifier,
            details: auditDetails);

        _instrumentation.SubmissionFinalisedAndPromoted(
            session.Value.SubmissionId,
            extractedIdentifier?.Type ?? "none",
            extractedIdentifier?.Value ?? "unassigned",
            session.Value.SchemaName,
            effectiveVersion,
            promotion.Value);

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
}
