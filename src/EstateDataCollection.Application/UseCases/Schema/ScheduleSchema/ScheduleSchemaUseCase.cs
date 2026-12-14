using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Models;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Validators;
using EstateDataCollection.Common;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Schema.ScheduleSchema;

public sealed class ScheduleSchemaUseCase(
    ISchemaRegistry schemaRegistry,
    ISchemaUpdatePolicyEvaluator updatePolicyEvaluator,
    IOptions<ValidationOptions> validationOptions,
    IOptions<ContractGroupOptions> contractGroupOptions,
    ScheduleSchemaUseCaseInstrumentation? instrumentation = null
) : IUseCase<ScheduleSchemaResult, ScheduleSchemaRequest>
{
    private readonly ScheduleSchemaUseCaseInstrumentation _instrumentation =
        instrumentation ?? new ScheduleSchemaUseCaseInstrumentation(NullLogger<ScheduleSchemaUseCase>.Instance);

    private readonly ValidationOptions _validationOptions =
        (validationOptions ?? throw new ArgumentNullException(nameof(validationOptions))).Value;

    private readonly ISchemaUpdatePolicyEvaluator _policyEvaluator =
        updatePolicyEvaluator ?? throw new ArgumentNullException(nameof(updatePolicyEvaluator));

    private readonly ContractGroupOptions _contractGroupOptions =
        (contractGroupOptions ?? throw new ArgumentNullException(nameof(contractGroupOptions))).Value;

    public async Task<Result<ScheduleSchemaResult>> ExecuteAsync(
        ScheduleSchemaRequest request,
        CancellationToken cancellationToken = default)
    {
        _instrumentation.UpdatingSchemaSchedule(request.SchemaName, request.Version);

        var existing = await schemaRegistry.GetExplicitSchemaAsync(request.SchemaName, request.Version, cancellationToken);
        if (existing.IsFailure)
        {
            return existing.Error;
        }

        var metadata = existing.Value.Metadata;
        if (metadata.IsDeleted)
        {
            _instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, SchemaValidationMessages.SchemaDeletedLogReason);
            return Error.Validation(ErrorCodes.SchemaDeleted, new { request.SchemaName, request.Version });
        }

        if (metadata.State == SchemaLifecycleState.Invalid)
        {
            _instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, SchemaValidationMessages.SchemaInvalidLogReason);
            return Error.Validation(ErrorCodes.SchemaInvalid, new { request.SchemaName, request.Version, metadata.ErrorSummary });
        }

        if (metadata.State == SchemaLifecycleState.Unvalidated)
        {
            _instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, SchemaValidationMessages.SchemaUnvalidatedLogReason);
            return Error.Validation(ErrorCodes.SchemaUnvalidated, new { request.SchemaName, request.Version, metadata.ErrorSummary });
        }

        if (metadata.IsRetired)
        {
            _instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, SchemaValidationMessages.SchemaRetiredLogReason);
            return Error.Validation(ErrorCodes.SchemaRetired, new { request.SchemaName, request.Version });
        }

        if (request.ValidationPolicy is not null)
        {
            var policyValidation = request.ValidationPolicy.ValidateDefinition();
            if (policyValidation.IsFailure)
            {
                return policyValidation.Error;
            }
        }

        var groupProfile = _contractGroupOptions.ResolveProfile(metadata.Group);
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
                    _validationOptions.DefaultIdentifierJsonPaths,
                    _validationOptions.RequireIdentifierOnFinalise);

                if (!alignment.IsValid)
                {
                    var validationErrors = alignment.Errors
                        .Select(e => new ValidationError(
                            string.IsNullOrWhiteSpace(e.Identifier) ? "identifierConfig.jsonPointer" : e.Identifier,
                            e.Message))
                        .ToList();
                    var summary = string.Join("; ", validationErrors.Select(e => e.Message));

                    _instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, summary);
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

        if (request.ValidationPolicy is not null)
        {
            metadata.ConfigureValidationPolicy(request.ValidationPolicy);
        }

        // Validate supported lifecycle action early
        if (action.HasValue &&
            action.Value is not (SchemaLifecycleAction.Schedule or SchemaLifecycleAction.Activate or SchemaLifecycleAction.Deprecate or SchemaLifecycleAction.Retire))
        {
            var msg = SchemaValidationMessages.UnsupportedLifecycleAction(action.Value.ToString());
            _instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, msg);
            return Error.Validation(ErrorCodes.SchemaInvalidSchedule, msg);
        }

        if (!action.HasValue &&
            !request.EffectiveFromUtc.HasValue &&
            request.IdentifierConfig is null &&
            request.ValidationPolicy is null)
        {
            var msg = SchemaValidationMessages.ScheduleRequiresInputField;
            _instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, msg);
            return Error.Validation(ErrorCodes.SchemaInvalidSchedule, msg);
        }

        var now = DateTimeOffset.UtcNow;
        var requestedTargetState = MapRequestedLifecycleState(action, request.EffectiveFromUtc, now);
        SchemaActivationPolicyDecision? activationDecision = null;

        if (requestedTargetState is SchemaLifecycleState.Active or SchemaLifecycleState.Scheduled)
        {
            var existingVersions = await LoadExistingVersionsSafeAsync(request.SchemaName, cancellationToken);
            activationDecision = _policyEvaluator.EvaluateActivation(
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
                _instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, err.Description);
                return err;
            }

            if (activationDecision.Outcome == SchemaActivationPolicyOutcome.RequiresConfirmation)
            {
                var prompt = activationDecision.ConfirmationPrompt!;
                var reason = string.Join(" ", prompt.Warnings);
                _instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, reason);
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
                        _instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, msg);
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
            _instrumentation.SchemaScheduleFailed(request.SchemaName, request.Version, ex.Message);
            return Error.Validation(ErrorCodes.SchemaInvalidSchedule, ex.Message);
        }

        var updateResult = await schemaRegistry.UpdateSchemaMetadataAsync(metadata, cancellationToken);
        if (updateResult.IsFailure)
        {
            return updateResult.Error;
        }

        if (activationDecision is not null)
        {
            foreach (var toRetire in activationDecision.VersionsToRetire)
            {
                toRetire.Retire();
                var retireResult = await schemaRegistry.UpdateSchemaMetadataAsync(toRetire, cancellationToken);
                if (retireResult.IsFailure)
                {
                    return retireResult.Error;
                }
            }

            foreach (var toDeprecate in activationDecision.VersionsToDeprecate)
            {
                toDeprecate.Deprecate();
                var deprecateResult = await schemaRegistry.UpdateSchemaMetadataAsync(toDeprecate, cancellationToken);
                if (deprecateResult.IsFailure)
                {
                    return deprecateResult.Error;
                }
            }
        }

        var stateNode = metadata.State.ToNode();
        _instrumentation.SchemaScheduleUpdated(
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
            ValidationPolicy: metadata.ValidationPolicy);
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

    private static SchemaLifecycleState? MapRequestedLifecycleState(
        SchemaLifecycleAction? action,
        DateTimeOffset? effectiveFromUtc,
        DateTimeOffset now)
    {
        return action switch
        {
            SchemaLifecycleAction.Activate => SchemaLifecycleState.Active,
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
