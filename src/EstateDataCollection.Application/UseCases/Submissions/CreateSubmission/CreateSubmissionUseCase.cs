using System.Text.Json;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Abstraction.Schemas;
using EstateDataCollection.Application.Abstraction.Submissions;
using EstateDataCollection.Application.Execution;
using EstateDataCollection.Application.Extensions;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.Models.Schemas;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Submissions.CreateSubmission;

public class CreateSubmissionUseCase(
    ISchemaRegistry registry,
    ISubmissionInfrastructure infrastructure,
    IOptions<ContractGroupOptions> contractGroupOptions,
    CreateSubmissionUseCaseInstrumentation instrumentation,
    IActorContext? actorContext = null,
    IIdempotencyStore? idempotencyStore = null,
    TimeProvider? timeProvider = null
) : IUseCase<CreateSubmissionResult, CreateSubmissionRequest>
{
    private const string IdempotencyScope = "create-submission";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<Result<CreateSubmissionResult>> ExecuteAsync(CreateSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        instrumentation.CreatingSubmissionSession(request.SchemaName, request.Version);

        var ownerScopeKey = actorContext is { IsAuthenticated: true }
            ? actorContext.GetOwnerOrganisationKey()
            : "anonymous";
        var requestFingerprint = $"{request.SchemaName.Trim().ToLowerInvariant()}:{request.Version?.ToString() ?? "active"}";

        if (idempotencyStore is not null && !string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            var existingIdem = await idempotencyStore.TryGetAsync(
                IdempotencyScope,
                ownerScopeKey,
                request.IdempotencyKey,
                cancellationToken);
            if (existingIdem is { IsSuccess: true, Value: { } cachedRecord })
            {
                if (!string.Equals(cachedRecord.RequestFingerprint, requestFingerprint, StringComparison.Ordinal))
                {
                    return Error.Conflict(ErrorCodes.IdempotencyKeyConflict);
                }

                var replayed = JsonSerializer.Deserialize<CreateSubmissionResult>(cachedRecord.ResponseJson);
                if (replayed is not null)
                {
                    return replayed;
                }
            }
        }

        var now = _timeProvider.GetUtcNow();

        var schemaResult = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.SchemaResolution,
            async () =>
            {
                var targetGroup = ContractGroupNames.Normalise(contractGroupOptions.Value.DefaultGroup);
                if (!request.Version.HasValue)
                {
                    return await registry.ResolveActiveSchemaAsync(
                        request.SchemaName,
                        now,
                        targetGroup,
                        cancellationToken);
                }

                var @explicit = await registry.GetExplicitSchemaAsync(request.SchemaName, request.Version.Value, cancellationToken);
                if (@explicit.IsFailure)
                {
                    return @explicit.Error;
                }

                var meta = @explicit.Value.Metadata;
                if (!string.Equals(ContractGroupNames.Normalise(meta.Group), targetGroup, StringComparison.OrdinalIgnoreCase))
                {
                    return Result<ResolvedSchema>.Failure(Error.NotFound(
                        ErrorCodes.SchemaNotFound,
                        new { request.SchemaName, Version = request.Version.Value }));
                }

                if (meta.IsRetired)
                {
                    instrumentation.SchemaRetired(request.SchemaName, request.Version.Value);
                    return Result<ResolvedSchema>.Failure(Error.Validation(ErrorCodes.SchemaRetired));
                }

                if (!meta.CanAcceptTrafficAt(now))
                {
                    return Result<ResolvedSchema>.Failure(Error.Validation(
                        ErrorCodes.SchemaNotActive,
                        new { request.SchemaName, Version = request.Version.Value }));
                }

                return @explicit;
            },
            resolved => new ProcessStepDetails(Summary: $"{resolved.Metadata.Name} v{resolved.Metadata.Version}"));

        if (schemaResult.IsFailure)
        {
            if (!string.Equals(schemaResult.Error.Code, ErrorCodes.SchemaRetired.GetName(), StringComparison.Ordinal))
            {
                var detail = string.Equals(schemaResult.Error.Code, ErrorCodes.SchemaNotActive.GetName(), StringComparison.Ordinal) && request.Version.HasValue
                    ? SubmissionMessages.SchemaVersionCannotAcceptTraffic(request.Version.Value)
                    : schemaResult.Error.Description ?? string.Empty;
                instrumentation.SchemaResolutionFailed(request.SchemaName, detail);
            }

            return schemaResult.Error;
        }

        var resolvedSchema = schemaResult.Value;

        var groupProfile = contractGroupOptions.Value.ResolveProfile(resolvedSchema.Metadata.Group);
        var pinningStrategy = request.Version.HasValue
            ? InFlightPinningStrategy.ExactVersion
            : groupProfile.UpdatePolicy?.InFlightPinning ?? InFlightPinningStrategy.ExactVersion;
        var pinnedPattern = request.Version.HasValue
            ? null
            : ComputePinPattern(resolvedSchema.Metadata.SemanticVersion, pinningStrategy);

        var ownerOrgKey = actorContext is { IsAuthenticated: true }
            ? actorContext.GetOwnerOrganisationKey()
            : null;
        var createdByActorId = actorContext is { IsAuthenticated: true }
            ? actorContext.ActorId
            : null;

        var submission = SubmissionSession.Create(
            resolvedSchema.Metadata.Name,
            resolvedSchema.Metadata.Version,
            resolvedSchema.Metadata.Group,
            resolvedSchema.Metadata.SemanticVersion,
            pinnedPattern,
            ownerOrgKey,
            createdByActorId);
        ExecutionScope.Current?.SetSubmissionContext(submission);

        var outcome = await ExecutionScope.StepAsync(
            SubmissionProcessCatalog.CreateSession,
            () => infrastructure.CreateSessionAsync(submission, cancellationToken),
            _ => new ProcessStepDetails(Summary: SubmissionMessages.CreatedSessionSummary(submission.SubmissionId)));

        if (outcome.IsFailure)
        {
            instrumentation.SubmissionSessionCreationFailed(request.SchemaName, outcome.Error.Description ?? string.Empty);
            return outcome.Error;
        }

        ExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.Succeeded,
            httpStatus: 201,
            message: SubmissionMessages.DraftSessionCreatedAudit(submission.SchemaName, submission.SchemaVersion));

        instrumentation.SubmissionSessionCreated(
            submission.SubmissionId,
            submission.SchemaName,
            submission.SchemaVersion);

        var resultPayload = new CreateSubmissionResult(
            submission.SubmissionId,
            submission.SchemaName,
            submission.SchemaVersion,
            submission.CreatedAtUtc);

        if (idempotencyStore is not null && !string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            await idempotencyStore.SaveAsync(
                IdempotencyScope,
                ownerScopeKey,
                request.IdempotencyKey,
                requestFingerprint,
                JsonSerializer.Serialize(resultPayload),
                TimeSpan.FromHours(24),
                cancellationToken);
        }

        return resultPayload;
    }

    private static string? ComputePinPattern(string? semanticVersion, InFlightPinningStrategy strategy)
    {
        if (SemanticVersionValue.TryParse(semanticVersion, out var parsed))
        {
            return parsed.BuildPinPattern(strategy);
        }

        return strategy == InFlightPinningStrategy.FloatLatestActive ? "*" : null;
    }
}
