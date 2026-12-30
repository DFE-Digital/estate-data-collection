using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Application.Validation.Identifiers;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Schemas.ScheduleSchema;

public sealed class ScheduleSchemaUseCase(
    ISchemaRegistry schemaRegistry,
    ISchemaUpdatePolicyEvaluator updatePolicyEvaluator,
    IOptions<ValidationOptions> validationOptions,
    IOptions<ContractGroupOptions> contractGroupOptions,
    ScheduleSchemaUseCaseInstrumentation instrumentation,
    IContractConsistencyAnalyser? consistencyAnalyser = null,
    IOptions<FileManagementOptions>? fileManagementOptions = null
) : IUseCase<ScheduleSchemaResult, ScheduleSchemaRequest>
{
    public async Task<Result<ScheduleSchemaResult>> ExecuteAsync(
        ScheduleSchemaRequest request,
        CancellationToken cancellationToken = default)
    {
        var schemaNameCheck = SchemaNameValidator.Validate(request.SchemaName);
        if (schemaNameCheck.IsFailure)
        {
            return schemaNameCheck.Error;
        }

        instrumentation.UpdatingSchemaSchedule(request.SchemaName, request.Version);

        var existing = await schemaRegistry.GetExplicitSchemaAsync(request.SchemaName, request.Version, cancellationToken);
        if (existing.IsFailure)
        {
            return existing.Error;
        }

        var metadata = existing.Value.Metadata;
        var originalTargetSnapshot = metadata.Clone();

        if (metadata.IsDeleted)
        {
            instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, SchemaValidationMessages.SchemaDeletedLogReason);
            return Error.Validation(ErrorCodes.SchemaDeleted, new { request.SchemaName, request.Version });
        }

        if (metadata.State == SchemaLifecycleState.Invalid)
        {
            instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, SchemaValidationMessages.SchemaInvalidLogReason);
            return Error.Validation(ErrorCodes.SchemaInvalid, new { request.SchemaName, request.Version, metadata.ErrorSummary });
        }

        if (metadata.State == SchemaLifecycleState.Unvalidated)
        {
            instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, SchemaValidationMessages.SchemaUnvalidatedLogReason);
            return Error.Validation(ErrorCodes.SchemaUnvalidated, new { request.SchemaName, request.Version, metadata.ErrorSummary });
        }

        if (metadata.IsRetired)
        {
            instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, SchemaValidationMessages.SchemaRetiredLogReason);
            return Error.Validation(ErrorCodes.SchemaRetired, new { request.SchemaName, request.Version });
        }

        SchemaValidationPolicy? validationPolicyToApply = null;
        var hasValidationPolicyUpdate = false;
        if (request.ValidationPolicy is not null)
        {
            var policyValidation = request.ValidationPolicy.ValidateDefinition();
            if (policyValidation.IsFailure)
            {
                return policyValidation.Error;
            }

            validationPolicyToApply = request.ValidationPolicy;
            hasValidationPolicyUpdate = true;
        }
        else if (request.ValidationPolicyPatch is { HasAnyOverride: true })
        {
            var patchValidation = request.ValidationPolicyPatch.ValidateDefinition();
            if (patchValidation.IsFailure)
            {
                return patchValidation.Error;
            }

            validationPolicyToApply = request.ValidationPolicyPatch.ApplyTo(metadata.ValidationPolicy);
            hasValidationPolicyUpdate = true;
        }
        else if (request.ClearValidationPolicy)
        {
            validationPolicyToApply = null;
            hasValidationPolicyUpdate = true;
        }

        if (request.FilePolicy is not null)
        {
            var filePolicyValidation = request.FilePolicy.ValidateDefinition();
            if (filePolicyValidation.IsFailure)
            {
                return filePolicyValidation.Error;
            }
        }

        var groupProfile = contractGroupOptions.Value.ResolveProfile(metadata.Group);

        if (consistencyAnalyser is not null &&
            (validationPolicyToApply is not null || request.FilePolicy is not null))
        {
            var governanceReport = consistencyAnalyser.Analyse(new ContractConsistencyAnalysisRequest(
                RawSchemaJson: metadata.RawJsonSchema,
                Rules: [],
                Profile: groupProfile.AnalyserProfile,
                ValidationPolicy: validationPolicyToApply,
                ValidationOptions: validationOptions.Value,
                GroupProfile: groupProfile,
                FilePolicy: request.FilePolicy,
                FileManagementOptions: fileManagementOptions?.Value ?? new FileManagementOptions()));

            if (governanceReport.Errors.Count > 0)
            {
                var summary = string.Join("; ", governanceReport.Errors.Select(e => e.Message));
                instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, summary);
                return Error.Validation(
                    ErrorCodes.SchemaVerificationFailed,
                    errors: governanceReport.Findings);
            }
        }

        var action = request.LifecycleAction;
        var isRetireOrDeprecateOnly = request.IdentifierConfig is null &&
                                      (action == SchemaLifecycleAction.Retire ||
                                       (action == SchemaLifecycleAction.Deprecate && !request.EffectiveFromUtc.HasValue));

        if (!isRetireOrDeprecateOnly)
        {
            var effectiveCandidate = request.IdentifierConfig ?? metadata.IdentifierConfig;
            var requireIdentifierAlignment =
                request.IdentifierConfig is not null ||
                groupProfile.AnalyserProfile.IdentifierAlignment == AnalyserCheckSeverity.Error;

            if (requireIdentifierAlignment)
            {
                var alignment = IdentifierSchemaValidator.ValidateAndAlign(
                    metadata.RawJsonSchema,
                    effectiveCandidate,
                    validationOptions.Value.DefaultIdentifierJsonPaths,
                    validationOptions.Value.RequireIdentifierOnFinalise);

                if (!alignment.IsValid)
                {
                    var validationErrors = alignment.Errors
                        .Select(e => new ValidationError(
                            string.IsNullOrWhiteSpace(e.Identifier) ? "identifierConfig.jsonPointer" : e.Identifier,
                            e.Message))
                        .ToList();
                    var summary = string.Join("; ", validationErrors.Select(e => e.Message));

                    instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, summary);
                    return Error.Validation(
                        ErrorCodes.SchemaInvalidIdentifierConfig,
                        new { Message = summary },
                        validationErrors);
                }

                if (effectiveCandidate is not null)
                {
                    metadata.ConfigureIdentifier(alignment.EffectiveConfig);
                }
            }
        }

        if (hasValidationPolicyUpdate)
        {
            metadata.ConfigureValidationPolicy(validationPolicyToApply);
        }

        if (request.FilePolicy is not null)
        {
            metadata.ConfigureFilePolicy(request.FilePolicy);
        }

        // Validate supported lifecycle action early
        if (action.HasValue &&
            action.Value is not (SchemaLifecycleAction.Schedule or SchemaLifecycleAction.Activate or SchemaLifecycleAction.Deprecate or SchemaLifecycleAction.Retire))
        {
            var msg = SchemaValidationMessages.UnsupportedLifecycleAction(action.Value.ToString());
            instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, msg);
            return Error.Validation(ErrorCodes.SchemaInvalidSchedule, msg);
        }

        if (!action.HasValue &&
            !request.EffectiveFromUtc.HasValue &&
            request.IdentifierConfig is null &&
            !hasValidationPolicyUpdate &&
            request.FilePolicy is null)
        {
            var msg = SchemaValidationMessages.ScheduleRequiresInputField;
            instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, msg);
            return Error.Validation(ErrorCodes.SchemaInvalidSchedule, msg);
        }

        var now = DateTimeOffset.UtcNow;
        var requestedTargetState = MapRequestedLifecycleState(action, request.EffectiveFromUtc, now);
        SchemaActivationPolicyDecision? activationDecision = null;

        if (requestedTargetState is SchemaLifecycleState.Active or SchemaLifecycleState.Scheduled)
        {
            var existingVersions = await LoadExistingVersionsSafeAsync(request.SchemaName, cancellationToken);
            activationDecision = updatePolicyEvaluator.EvaluateActivation(
                groupProfile,
                metadata,
                request.EffectiveFromUtc,
                request.EffectiveToUtc,
                requestedTargetState,
                existingVersions,
                request.ConflictResolution,
                request.ConfirmMissingEffectiveDate,
                now);

            if (activationDecision.Outcome == SchemaActivationPolicyOutcome.Blocked)
            {
                var err = activationDecision.BlockingError
                    ?? Error.Conflict(ErrorCodes.SchemaActiveVersionConflict, new { request.SchemaName, request.Version, Group = groupProfile.Name });
                instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, err.Description);
                return err;
            }

            if (activationDecision.Outcome == SchemaActivationPolicyOutcome.RequiresConfirmation)
            {
                var prompt = activationDecision.ConfirmationPrompt!;
                var reason = string.Join(" ", prompt.Warnings);
                instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, reason);
                return Error.Conflict(
                    ErrorCodes.SchemaActivationRequiresConfirmation,
                    new { request.SchemaName, request.Version, Reason = reason },
                    details: prompt);
            }
        }

        try
        {
            if (action.HasValue)
            {
                switch (action.Value)
                {
                    case SchemaLifecycleAction.Deprecate:
                        if (request.EffectiveFromUtc.HasValue)
                        {
                            metadata.ScheduleActivation(request.EffectiveFromUtc.Value, request.EffectiveToUtc);
                        }
                        metadata.Deprecate();
                        break;

                    case SchemaLifecycleAction.Retire:
                        metadata.Retire();
                        break;

                    case SchemaLifecycleAction.Schedule:
                    case SchemaLifecycleAction.Activate:
                        var effectiveFrom = activationDecision?.ResolvedEffectiveFromUtc ?? request.EffectiveFromUtc ?? now;
                        metadata.ScheduleActivation(effectiveFrom, request.EffectiveToUtc);
                        break;

                    default:
                        var msg = SchemaValidationMessages.UnsupportedLifecycleAction(action.Value.ToString());
                        instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, msg);
                        return Error.Validation(ErrorCodes.SchemaInvalidSchedule, msg);
                }
            }
            else if (request.EffectiveFromUtc.HasValue)
            {
                var effectiveFrom = activationDecision?.ResolvedEffectiveFromUtc ?? request.EffectiveFromUtc.Value;
                metadata.ScheduleActivation(effectiveFrom, request.EffectiveToUtc);
            }
        }
        catch (Exception ex)
        {
            instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, ex.Message);
            return Error.Validation(ErrorCodes.SchemaInvalidSchedule, ex.Message);
        }

        var updateResult = await schemaRegistry.UpdateSchemaMetadataAsync(metadata, cancellationToken);
        if (updateResult.IsFailure)
        {
            return updateResult.Error;
        }

        if (activationDecision is not null &&
            (activationDecision.VersionsToRetire.Count > 0 || activationDecision.VersionsToDeprecate.Count > 0))
        {
            var rollbackSnapshots = new List<SchemaMetadata>(
                activationDecision.VersionsToRetire.Count + activationDecision.VersionsToDeprecate.Count + 1)
            {
                originalTargetSnapshot
            };

            foreach (var toRetire in activationDecision.VersionsToRetire)
            {
                var previousSnapshot = toRetire.Clone();
                toRetire.Retire();
                var retireResult = await schemaRegistry.UpdateSchemaMetadataAsync(toRetire, cancellationToken);
                if (retireResult is { IsFailure: true })
                {
                    await RollbackScheduleMutationsAsync(rollbackSnapshots);
                    return retireResult.Error;
                }

                rollbackSnapshots.Add(previousSnapshot);
            }

            foreach (var toDeprecate in activationDecision.VersionsToDeprecate)
            {
                var previousSnapshot = toDeprecate.Clone();
                toDeprecate.Deprecate();
                var deprecateResult = await schemaRegistry.UpdateSchemaMetadataAsync(toDeprecate, cancellationToken);
                if (deprecateResult is { IsFailure: true })
                {
                    await RollbackScheduleMutationsAsync(rollbackSnapshots);
                    return deprecateResult.Error;
                }

                rollbackSnapshots.Add(previousSnapshot);
            }
        }

        var stateNode = metadata.State.ToNode();
        instrumentation.SchemaScheduleUpdated(
            metadata.Name,
            metadata.Version,
            stateNode.Name,
            metadata.EffectiveFromUtc,
            metadata.EffectiveToUtc);

        return new ScheduleSchemaResult(
            SchemaName: metadata.Name,
            Version: metadata.Version,
            State: stateNode,
            EffectiveFromUtc: metadata.EffectiveFromUtc,
            EffectiveToUtc: metadata.EffectiveToUtc,
            Sha256Hash: metadata.Sha256Hash,
            IdentifierConfig: metadata.IdentifierConfig,
            ValidationPolicy: metadata.ValidationPolicy,
            FilePolicy: metadata.FilePolicy);
    }

    private async Task<IReadOnlyList<SchemaMetadata>> LoadExistingVersionsSafeAsync(
        string schemaName,
        CancellationToken cancellationToken)
    {
        var listResult = await schemaRegistry.ListSchemasAsync(schemaName, cancellationToken);
        return listResult is { IsSuccess: true, Value: not null }
            ? listResult.Value
            : [];
    }

    private async Task RollbackScheduleMutationsAsync(IReadOnlyList<SchemaMetadata> snapshots)
    {
        // Restore in reverse order (transitioned previous versions first, then target schema)
        for (var i = snapshots.Count - 1; i >= 0; i--)
        {
            var snapshot = snapshots[i];
            try
            {
                var restoreResult = await schemaRegistry.UpdateSchemaMetadataAsync(snapshot, CancellationToken.None);
                if (restoreResult is { IsFailure: true })
                {
                    instrumentation.SchemaScheduleRollbackFailed(
                        snapshot.Name,
                        snapshot.Version,
                        restoreResult.Error.Description ?? restoreResult.Error.Code);
                }
            }
            catch (Exception ex)
            {
                instrumentation.SchemaScheduleRollbackFailed(snapshot.Name, snapshot.Version, ex.Message);
            }
        }
    }

    private static SchemaLifecycleState? MapRequestedLifecycleState(
        SchemaLifecycleAction? action,
        DateTimeOffset? effectiveFromUtc,
        DateTimeOffset now)
    {
        return action switch
        {
            SchemaLifecycleAction.Activate => effectiveFromUtc.HasValue && effectiveFromUtc.Value > now
                ? SchemaLifecycleState.Scheduled
                : SchemaLifecycleState.Active,
            SchemaLifecycleAction.Schedule => !effectiveFromUtc.HasValue || effectiveFromUtc.Value <= now
                ? SchemaLifecycleState.Active
                : SchemaLifecycleState.Scheduled,
            SchemaLifecycleAction.Deprecate => SchemaLifecycleState.Deprecated,
            SchemaLifecycleAction.Retire => SchemaLifecycleState.Retired,
            null when effectiveFromUtc.HasValue => effectiveFromUtc.Value <= now
                ? SchemaLifecycleState.Active
                : SchemaLifecycleState.Scheduled,
            _ => null
        };
    }
}
