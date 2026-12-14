using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.Models.Contracts;
using EstateDataCollection.Application.Models.Options;
using EstateDataCollection.Application.UseCases.Submissions.Audit;
using EstateDataCollection.Common.Extensions;
using EstateDataCollection.Common.Messages;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Domain.Schema;
using EstateDataCollection.Domain.Submission;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.UseCases.Submissions.CreateSubmission;

public class CreateSubmissionUseCase(
    ISchemaRegistry registry,
    ISubmissionInfrastructure infrastructure,
    IOptions<ContractGroupOptions> contractGroupOptions,
    CreateSubmissionUseCaseInstrumentation? instrumentation = null
) : IUseCase<CreateSubmissionResult, CreateSubmissionRequest>
{
    private readonly CreateSubmissionUseCaseInstrumentation _instrumentation =
        instrumentation ?? new CreateSubmissionUseCaseInstrumentation(NullLogger<CreateSubmissionUseCase>.Instance);
    private readonly ContractGroupOptions _contractGroupOptions =
        (contractGroupOptions ?? throw new ArgumentNullException(nameof(contractGroupOptions))).Value;

    public async Task<Result<CreateSubmissionResult>> ExecuteAsync(CreateSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        _instrumentation.CreatingSubmissionSession(request.SchemaName, request.Version);

        var schemaResult = await SubmissionExecutionScope.StepAsync(
            SubmissionProcessCatalog.SchemaResolution,
            async () =>
            {
                if (!request.Version.HasValue)
                {
                    return await registry.ResolveActiveSchemaAsync(request.SchemaName, DateTimeOffset.UtcNow, cancellationToken);
                }

                var @explicit = await registry.GetExplicitSchemaAsync(request.SchemaName, request.Version.Value, cancellationToken);
                if (@explicit.IsFailure)
                {
                    return @explicit.Error;
                }

                if (@explicit.Value.Metadata.IsRetired)
                {
                    _instrumentation.SchemaRetired(request.SchemaName, request.Version.Value);
                    return Result<ResolvedSchema>.Failure(Error.Validation(ErrorCodes.SchemaRetired));
                }

                var meta = @explicit.Value.Metadata;
                if (!meta.CanAcceptTrafficAt(DateTimeOffset.UtcNow))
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
                _instrumentation.SchemaResolutionFailed(request.SchemaName, detail);
            }

            return schemaResult.Error;
        }

        var resolvedSchema = schemaResult.Value;
        var groupProfile = _contractGroupOptions.ResolveProfile(resolvedSchema.Metadata.Group);
        var pinningStrategy = groupProfile.UpdatePolicy?.InFlightPinning ?? InFlightPinningStrategy.ExactVersion;
        var pinnedPattern = ComputePinPattern(resolvedSchema.Metadata.SemanticVersion, pinningStrategy);

        var submission = SubmissionSession.Create(
            resolvedSchema.Metadata.Name,
            resolvedSchema.Metadata.Version,
            resolvedSchema.Metadata.Group,
            resolvedSchema.Metadata.SemanticVersion,
            pinnedPattern);
        SubmissionExecutionScope.Current?.SetSubmissionContext(submission);

        var outcome = await SubmissionExecutionScope.StepAsync(
            SubmissionProcessCatalog.CreateSession,
            () => infrastructure.CreateSessionAsync(submission, cancellationToken),
            _ => new ProcessStepDetails(Summary: SubmissionMessages.CreatedSessionSummary(submission.SubmissionId)));

        if (outcome.IsFailure)
        {
            _instrumentation.SubmissionSessionCreationFailed(request.SchemaName, outcome.Error.Description ?? string.Empty);
            return outcome.Error;
        }

        SubmissionExecutionScope.Current?.SetAuditOutcome(
            outcomeStatus: SubmissionAuditOutcomeStatus.Succeeded,
            httpStatus: 201,
            message: SubmissionMessages.DraftSessionCreatedAudit(submission.SchemaName, submission.SchemaVersion));

        _instrumentation.SubmissionSessionCreated(
            submission.SubmissionId,
            submission.SchemaName,
            submission.SchemaVersion);

        return new CreateSubmissionResult(
            submission.SubmissionId,
            submission.SchemaName,
            submission.SchemaVersion,
            submission.CreatedAtUtc);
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
